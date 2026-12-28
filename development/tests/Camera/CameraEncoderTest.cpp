// Exercise the real encoder in a private working directory, without a game window.
#define NOMINMAX
#include "../../CameraCapture/Encoder.h"
#include <cstdio>

int wmain(int argc, wchar_t** argv) {
    if (argc != 3) return 1;
    constexpr int width = 2560, height = 1440, frames = 61;
    try {
        ULARGE_INTEGER available{};
        winrt::check_bool(GetDiskFreeSpaceExW(L".", &available, nullptr, nullptr));
        try {
            checkRecordingSpace(available.QuadPart);
            return 2;
        } catch (const LowDiskSpace&) {}
        FILE* file = _wfopen(L"game.pcm", L"wbx");
        if (!file) return 3;
        std::vector<short> audio(frames * 1600);
        for (size_t i = 0; i < audio.size(); ++i)
            audio[i] = short(((i / 2) % 120) * 120 - 7200);
        if (fwrite(audio.data(), sizeof(short), audio.size(), file) != audio.size() || fclose(file)) return 4;
        Encoder encoder;
        auto codec = Encoder::choose(argv[1], width, height);
        if (wcscmp(argv[2], L"cpu") == 0) {
            if (!Encoder::canEncode(argv[1], width, height, Encoder::Codec::Cpu)) return 6;
            codec = Encoder::Codec::Cpu;
        }
        printf("Testing %ls\n", Encoder::options(codec));
        encoder.start(argv[1], width, height, codec);
        std::vector<BYTE> pixels(width * height * 4);
        // Full-range RGB patches for black, shadows, midtones, white and primaries.
        constexpr BYTE bars[][3] = {
            {0,0,0}, {8,8,8}, {16,16,16}, {32,32,32}, {128,128,128}, {255,255,255},
            {255,0,0}, {0,255,0}, {0,0,255}
        };
        for (int i = 0; i < frames; ++i) {
            for (int y = 0; y < height; ++y) {
                BYTE* p = pixels.data() + y * width * 4;
                for (int x = 0; x < width; ++x) {
                    if (y < 128) {
                        const int bar = x / 256;
                        if (bar == 9) {
                            // A rotating gray level identifies presentation order.
                            p[0] = p[1] = p[2] = BYTE((i % 16) * 16);
                        } else {
                            p[0] = bars[bar][2];
                            p[1] = bars[bar][1];
                            p[2] = bars[bar][0];
                        }
                        p[3] = 255;
                        p += 4;
                        continue;
                    }
                    *p++ = BYTE(x + i);
                    *p++ = BYTE(y - 3*i);
                    *p++ = BYTE(x ^ y ^ i);
                    *p++ = 255;
                }
            }
            encoder.write(pixels);
        }
        volatile LONG command = 2;
        encoder.finish(frames, command);
        return 0;
    } catch (const winrt::hresult_error& e) {
        fwprintf(stderr, L"%s\n", e.message().c_str());
    } catch (const std::exception& e) {
        fprintf(stderr, "%s\n", e.what());
    }
    return 5;
}
