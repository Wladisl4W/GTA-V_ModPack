// Window-only receiver. Each acknowledgement reserves one fresh rendered
// frame in an ordered GPU readback queue. No pending slot can be reused.
#define NOMINMAX
#include <windows.h>
#include <dwmapi.h>
#include <d3d11.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <audioclientactivationparams.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <algorithm>
#include <cstdio>
#include <memory>
#include <string>
#include <vector>
#include <stdexcept>
#include "Encoder.h"

using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;

struct Channel {
    volatile LONG command;  // 0 wait, 1 sound, 2 video, -1 abort
    volatile LONG requested;
    volatile LONG status;   // -3 no encoder, -2 low disk space, 1 ready, 2 recording audio, 3 video ready, 4 finished
    volatile LONG written;  // frames submitted to private staging slots
    volatile LONG sound;
    volatile LONG settle; // first frame, hard cut or spatial jump
    volatile LONGLONG requestTime; // QPC in 100 ns units
    volatile LONG sceneRevision; // odd while GTA is streaming again
};
static_assert(offsetof(Channel,requestTime) == 24);
static Channel* channel;
static handle requestedEvent;
static HWND window;
static DWORD pid;
static ULONGLONG deadline;

static void checkSession() {
    DWORD current = 0;
    GetWindowThreadProcessId(window, &current);
    if (channel->command < 0 || current != pid || IsIconic(window) || GetForegroundWindow() != window)
        throw std::runtime_error("Cancelled, game window closed or focus lost");
    if (GetTickCount64() > deadline) throw std::runtime_error("Game handshake timed out");
}

// Only for discontinuities. Measure both global flicker and local changes
// (e.g. a model or a texture arriving) while the camera and world are held.
// Compare with the start of the quiet interval too, to catch gradual fades.
struct SceneProbe {
    static constexpr int cols = 192, rows = 108, tile = 12;
    using Image = std::vector<BYTE>;
    Image anchor, last;
    long long since = 0, previous = 0;
    int observations = 0, quiet = 0;
    LONG revision = -1;

    static bool similar(const Image& a, const Image& b) {
        int error = 0, changedTiles = 0;
        for (int y = 0; y < rows; y += tile) {
            for (int x = 0; x < cols; x += tile) {
                int local = 0;
                for (int j = y; j < y + tile; ++j)
                    for (int k = j * cols + x; k < j * cols + x + tile; ++k)
                        local += std::abs(int(a[k]) - int(b[k]));
                error += local;
                if (local > 6 * tile * tile) ++changedTiles;
            }
        }
        // Tolerate a small moving area (spray, particles, animated signs).
        return error < cols * rows * 1.25 && changedTiles <= 3;
    }

    bool ready(const D3D11_MAPPED_SUBRESOURCE& map, int w, int h, long long stamp, LONG version) {
        ++observations;
        Image current(cols * rows);
        for (int y = 0; y < rows; ++y) {
            auto row = static_cast<const BYTE*>(map.pData) + ((2*y+1) * h / (2*rows)) * map.RowPitch;
            for (int x = 0; x < cols; ++x) {
                auto p = row + ((2*x+1) * w / (2*cols)) * 4;
                current[y * cols + x] = BYTE((p[0] + 6*p[1] + 3*p[2]) / 10);
            }
        }
        if (version != revision || (version & 1) || anchor.empty() ||
            !similar(current, last) || !similar(current, anchor)) {
            anchor = current;
            revision = version;
            since = stamp;
            quiet = 0;
        } else ++quiet;
        last.swap(current);
        previous = stamp;
        return quiet >= 4 && stamp - since >= 1500000; // 150 ms in WGC time
    }
};

// WASAPI application loopback excludes the microphone and the rest of the desktop.
struct AudioActivation : implements<AudioActivation, IActivateAudioInterfaceCompletionHandler> {
    handle done{ CreateEventW(nullptr, TRUE, FALSE, nullptr) };
    com_ptr<IAudioClient> client;
    HRESULT result = E_PENDING;
    HRESULT __stdcall ActivateCompleted(IActivateAudioInterfaceAsyncOperation* operation) noexcept override {
        com_ptr<::IUnknown> object;
        HRESULT hr = operation->GetActivateResult(&result, object.put());
        if (FAILED(hr)) result = hr;
        if (SUCCEEDED(result) && object) result = object->QueryInterface(IID_PPV_ARGS(client.put()));
        SetEvent(done.get());
        return S_OK;
    }
};

struct Sound {
    com_ptr<IAudioClient> client;
    com_ptr<IAudioCaptureClient> stream;
    handle available{ CreateEventW(nullptr, FALSE, FALSE, nullptr) };
    void open() {
        AUDIOCLIENT_ACTIVATION_PARAMS settings{};
        settings.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
        settings.ProcessLoopbackParams.TargetProcessId = pid;
        settings.ProcessLoopbackParams.ProcessLoopbackMode = PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;
        PROPVARIANT params{};
        params.vt = VT_BLOB;
        params.blob = {sizeof(settings), reinterpret_cast<BYTE*>(&settings)};
        auto handler = make_self<AudioActivation>();
        com_ptr<IActivateAudioInterfaceAsyncOperation> op;
        check_hresult(ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
            __uuidof(IAudioClient), &params, handler.get(), op.put()));
        if (WaitForSingleObject(handler->done.get(), 4000) != WAIT_OBJECT_0) throw std::runtime_error("Audio timeout");
        check_hresult(handler->result);
        client = handler->client;
        if (!client) throw std::runtime_error("No game audio device");
        WAVEFORMATEX fmt{WAVE_FORMAT_PCM,2,48000,192000,4,16,0};
        check_hresult(client->Initialize(AUDCLNT_SHAREMODE_SHARED,
            AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK, 0, 0, &fmt, nullptr));
        check_hresult(client->SetEventHandle(available.get()));
        check_hresult(client->GetService(IID_PPV_ARGS(stream.put())));
    }
    void record(int frames) {
        std::vector<short> pcm(static_cast<size_t>(frames) * 1600); // stereo, 800 samples/frame
        size_t used = 0;
        check_hresult(client->Start());
        InterlockedExchange(&channel->status, 2);
        while (channel->command == 1) {
            checkSession();
            WaitForSingleObject(available.get(), 10);
            for (;;) {
                UINT32 count = 0;
                check_hresult(stream->GetNextPacketSize(&count));
                if (!count) break;
                BYTE* data = nullptr;
                DWORD flags = 0;
                check_hresult(stream->GetBuffer(&data, &count, &flags, nullptr, nullptr));
                size_t n = std::min(pcm.size() - used, size_t(count) * 2);
                if (data && !(flags & AUDCLNT_BUFFERFLAGS_SILENT)) memcpy(pcm.data() + used, data, n * 2);
                used += n;
                check_hresult(stream->ReleaseBuffer(count));
            }
        }
        client->Stop();
        checkSession();
        int peak = 0;
        for (short v : pcm) peak = std::max(peak, abs(int(v)));
        fprintf(stderr, "Audio: %zu/%zu stereo frames, peak %d\n", used/2, pcm.size()/2, peak);
        if (peak) InterlockedExchange(&channel->sound, 1);
        checkRecordingSpace(pcm.size() * sizeof(short));
        FILE* file = _wfopen(L"game.pcm", L"wbx");
        if (!file) throw std::runtime_error("Cannot create audio");
        auto count = fwrite(pcm.data(), 2, pcm.size(), file);
        if (fclose(file) != 0 || count != pcm.size()) throw std::runtime_error("Audio write failed");
    }
};

static void run(int total, const wchar_t* ffmpeg) {
    checkSession();
    checkRecordingSpace(ULONGLONG(total) * 800 * 4);
    if (!GraphicsCaptureSession::IsSupported()) throw std::runtime_error("Window capture unavailable");
    auto factory = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
    GraphicsCaptureItem item{nullptr};
    check_hresult(factory->CreateForWindow(window, guid_of<GraphicsCaptureItem>(), put_abi(item)));
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    check_hresult(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        nullptr,0,D3D11_SDK_VERSION,device.put(),nullptr,context.put()));
    IDirect3DDevice projected{nullptr};
    check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(),
        reinterpret_cast<::IInspectable**>(put_abi(projected))));
    auto size = item.Size();
    auto pool = Direct3D11CaptureFramePool::CreateFreeThreaded(projected,
        DirectXPixelFormat::B8G8R8A8UIntNormalized, 3, size);
    auto arrival = std::make_shared<handle>(CreateEventW(nullptr,FALSE,FALSE,nullptr));
    check_bool(bool(*arrival));
    auto notify = pool.FrameArrived(auto_revoke,
        [arrival](auto const&, auto const&) { SetEvent(arrival->get()); });
    auto session = pool.CreateCaptureSession(item);
    session.IsCursorCaptureEnabled(false);
    RECT client{}, bounds{}, outside{};
    POINT origin{};
    check_bool(GetClientRect(window, &client));
    check_bool(GetWindowRect(window, &outside));
    check_bool(ClientToScreen(window, &origin));
    check_hresult(DwmGetWindowAttribute(window, DWMWA_EXTENDED_FRAME_BOUNDS, &bounds, sizeof(bounds)));
    // The WGC item includes out-of-client borders on some Windows builds.
    // The delivered image can be smaller than that allocation.
    session.StartCapture();
    for (;;) {
        checkSession();
        auto first = pool.TryGetNextFrame();
        if (!first) { WaitForSingleObject(arrival->get(), 100); continue; }
        auto actual = first.ContentSize();
        fprintf(stderr, "Initial item %dx%d, pixels %dx%d, DWM %ldx%ld, window %ldx%ld, client %ldx%ld\n",
            size.Width, size.Height, actual.Width, actual.Height, bounds.right-bounds.left, bounds.bottom-bounds.top,
            outside.right-outside.left, outside.bottom-outside.top, client.right, client.bottom);
        if (actual.Width > size.Width || actual.Height > size.Height) {
            first.Close();
            pool.Recreate(projected,DirectXPixelFormat::B8G8R8A8UIntNormalized,3,actual);
        }
        size = actual;
        break;
    }
    int x = size.Width == client.right ? 0 : origin.x -
        (size.Width == outside.right-outside.left ? outside.left : bounds.left);
    int y = size.Height == client.bottom ? 0 : origin.y -
        (size.Height == outside.bottom-outside.top ? outside.top : bounds.top);
    int width = client.right & ~1, height = client.bottom & ~1;
    fprintf(stderr, "WGC %d x %d client %d x %d at %d,%d\n", size.Width,size.Height,width,height,x,y);
    if (width < 640 || height < 360 || x < 0 || y < 0 || x + width > size.Width || y + height > size.Height)
        throw std::runtime_error("Invalid window dimensions");
    Encoder::Codec codec;
    try {
        codec = Encoder::choose(ffmpeg, width, height);
    } catch (const std::runtime_error&) {
        InterlockedExchange(&channel->status, -3);
        throw;
    }
    fprintf(stderr, "Video encoder: %ls\n", Encoder::options(codec));
    checkSession();
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = width; desc.Height = height; desc.MipLevels = desc.ArraySize = 1;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM; desc.SampleDesc.Count = 1;
    desc.Usage = D3D11_USAGE_STAGING; desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    // Keep multiple immutable copies in flight. Backpressure only occurs
    // when the GPU or encoder hasn't freed the oldest slot.
    constexpr int slots = 8;
    com_ptr<ID3D11Texture2D> staging[slots];
    for (auto& texture : staging) check_hresult(device->CreateTexture2D(&desc, nullptr, texture.put()));
    D3D11_BOX area{UINT(x),UINT(y),0,UINT(x+width),UINT(y+height),1};
    std::vector<BYTE> pixels(size_t(width) * height * 4);
    Sound audio;
    audio.open();
    InterlockedExchange(&channel->status, 1);
    while (!channel->command) { checkSession(); Sleep(2); }
    checkSession();
    deadline = GetTickCount64() + 15000 + ULONGLONG(total) * 1000 / 60;
    audio.record(total);
    Encoder encoder;
    encoder.start(ffmpeg, width, height, codec);
    InterlockedExchange(&channel->status, 3);
    auto started = GetTickCount64();
    int sent = 0;
    LONGLONG lastCapturedStamp = 0;
    auto drainOldest = [&](bool block) {
        auto texture = staging[sent % slots].get();
        D3D11_MAPPED_SUBRESOURCE mapped{};
        for (;;) {
            checkSession();
            HRESULT hr = context->Map(texture,0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&mapped);
            if (hr != DXGI_ERROR_WAS_STILL_DRAWING) { check_hresult(hr); break; }
            if (!block) return false;
            Sleep(1);
        }
        for (int row = 0; row < height; ++row)
            memcpy(pixels.data() + size_t(row)*width*4,
                static_cast<BYTE*>(mapped.pData) + size_t(row)*mapped.RowPitch, size_t(width)*4);
        context->Unmap(texture,0);
        encoder.write(pixels);
        ++sent;
        return true;
    };
    for (int i = 0; i < total; ++i) {
        deadline = GetTickCount64() + 30000;
        if (i - sent == slots) drainOldest(true);
        while (channel->requested < i) {
            checkSession();
            if (sent < i && drainOldest(false)) continue;
            if (requestedEvent) WaitForSingleObject(requestedEvent.get(),100);
            else Sleep(1);
        }
        auto after = channel->requestTime;
        if (!after) { // Older plugin without a timestamped handshake.
            LARGE_INTEGER qpc{}, frequency{};
            QueryPerformanceCounter(&qpc);
            QueryPerformanceFrequency(&frequency);
            after = static_cast<long long>(qpc.QuadPart * (1e7 / frequency.QuadPart));
        }
        bool settle = channel->settle != 0;
        SceneProbe probe;
        for (;;) {
            checkSession();
            auto frame = pool.TryGetNextFrame();
            if (!frame) { WaitForSingleObject(arrival->get(),100); continue; }
            auto stamp = frame.SystemRelativeTime().count();
            if (stamp < after || stamp <= lastCapturedStamp || (settle && stamp - probe.previous < 200000)) {
                frame.Close();
                continue;
            }
            if (frame.ContentSize().Width != size.Width || frame.ContentSize().Height != size.Height) {
                fprintf(stderr, "Changed to %dx%d\n", frame.ContentSize().Width,frame.ContentSize().Height);
                throw std::runtime_error("Window resized");
            }
            com_ptr<ID3D11Texture2D> tex;
            auto interop = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
            check_hresult(interop->GetInterface(IID_PPV_ARGS(tex.put())));
            context->CopySubresourceRegion(staging[i % slots].get(),0,0,0,0,tex.get(),0,&area);
            context->Flush();
            frame.Close();
            if (settle) {
                auto texture = staging[i % slots].get();
                D3D11_MAPPED_SUBRESOURCE mapped{};
                check_hresult(context->Map(texture,0,D3D11_MAP_READ,0,&mapped));
                bool ok = probe.ready(mapped,width,height,stamp,channel->sceneRevision);
                context->Unmap(texture,0);
                if (!ok || probe.revision != channel->sceneRevision) continue;
                fprintf(stderr, "Scene %d stable after %lld ms, %d probes, revision %ld\n",
                    i, (stamp-after)/10000, probe.observations, probe.revision);
            }
            lastCapturedStamp = stamp;
            break;
        }
        if (i+1 == total) while (sent < total) drainOldest(true);
        InterlockedExchange(&channel->written, i + 1);
        if (i == 0 || (i+1) % 60 == 0 || i+1 == total)
            fprintf(stderr, "Captured %d/%d at %llu ms, sent %d\n", i+1, total, GetTickCount64() - started, sent);
    }
    notify.revoke();
    session.Close();
    pool.Close();
    encoder.finish(total, channel->command);
    InterlockedExchange(&channel->status, 4);
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 6) return 1;
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    window = reinterpret_cast<HWND>(_wcstoui64(argv[1],nullptr,10));
    pid = wcstoul(argv[2],nullptr,10);
    int count = _wtoi(argv[4]);
    if (!pid || count < 1 || count > 36000) return 1;
    handle file{OpenFileMappingW(FILE_MAP_WRITE, FALSE, argv[3])};
    if (!file) return 1;
    channel = static_cast<Channel*>(MapViewOfFile(file.get(), FILE_MAP_WRITE,0,0,64));
    if (!channel) return 1;
    requestedEvent.attach(OpenEventW(SYNCHRONIZE, FALSE, (std::wstring(argv[3]) + L"-request").c_str()));
    if (!freopen("capture.log","wx",stderr)) return 1;
    setvbuf(stderr, nullptr, _IONBF, 0);
    deadline = GetTickCount64() + 30000;
    try {
        init_apartment(apartment_type::multi_threaded);
        run(count, argv[5]);
        fprintf(stderr, "Complete: %d frames\n", count);
        return 0;
    }
    catch (const hresult_error& e) { fprintf(stderr,"HRESULT %08x %s\n", unsigned(e.code()), to_string(e.message()).c_str()); }
    catch (const LowDiskSpace& e) {
        InterlockedExchange(&channel->status, -2);
        fprintf(stderr, "Error: %s\n", e.what());
    }
    catch (const std::exception& e) { fprintf(stderr, "Error: %s\n", e.what()); }
    return 2;
}
