#pragma once
#include <windows.h>
#include <winrt/base.h>
#include <algorithm>
#include <stdexcept>
#include <string>
#include <vector>

struct LowDiskSpace : std::runtime_error {
    LowDiskSpace() : std::runtime_error("Less than 2 GiB of recording headroom") {}
};

// The worker runs in the take's output directory. Reserve space for buffered
// packets and MP4 finalization without estimating compression from scene content.
inline void checkRecordingSpace(ULONGLONG audioBytes = 0) {
    ULARGE_INTEGER available{};
    winrt::check_bool(GetDiskFreeSpaceExW(L".", &available, nullptr, nullptr));
    if (available.QuadPart < (2ull << 30) + audioBytes) throw LowDiskSpace();
}

struct Encoder {
    enum class Codec { Nvenc, Cpu };
    static const wchar_t* options(Codec codec) {
        return codec == Codec::Nvenc
            ? L" -c:v h264_nvenc -preset p5 -rc vbr -cq 16 -b:v 0"
            : L" -c:v libx264 -preset veryfast -crf 16";
    }

    // An encoder listing cannot tell if the driver can open a session at
    // the requested resolution. Probe before audio starts, without consuming
    // a game frame or creating a partial output file.
    static bool canEncode(const wchar_t* ffmpeg, UINT width, UINT height, Codec codec) {
        std::wstring args = L"ffmpeg -nostdin -loglevel error -f lavfi -i color=black:s="
            + std::to_wstring(width) + L"x" + std::to_wstring(height) + L":r=60"
            L" -frames:v 1 -pix_fmt yuv420p" + options(codec) + L" -f null -";
        STARTUPINFOW si{sizeof(si)};
        PROCESS_INFORMATION pi{};
        if (!CreateProcessW(ffmpeg, args.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW,
                nullptr, nullptr, &si, &pi)) return false;
        CloseHandle(pi.hThread);
        winrt::handle child{pi.hProcess};
        if (WaitForSingleObject(child.get(), 6000) != WAIT_OBJECT_0) {
            TerminateProcess(child.get(), 1);
            return false;
        }
        DWORD code = 1;
        return GetExitCodeProcess(child.get(), &code) && code == 0;
    }

    static Codec choose(const wchar_t* ffmpeg, UINT width, UINT height) {
        if (canEncode(ffmpeg, width, height, Codec::Nvenc)) return Codec::Nvenc;
        if (canEncode(ffmpeg, width, height, Codec::Cpu)) return Codec::Cpu;
        throw std::runtime_error("FFmpeg failed both NVENC and CPU H.264 probes");
    }

    winrt::handle input, process;
    size_t frameBytes{};
    int written{};
    void start(const wchar_t* ffmpeg, UINT width, UINT height, Codec codec) {
        frameBytes = size_t(width) * height * 4;
        SECURITY_ATTRIBUTES sa{sizeof(sa),nullptr,TRUE};
        winrt::handle readPipe;
        winrt::check_bool(CreatePipe(readPipe.put(), input.put(), &sa, 1024*1024));
        winrt::check_bool(SetHandleInformation(input.get(), HANDLE_FLAG_INHERIT, 0));
        winrt::handle log{ CreateFileW(L"encoder.log", GENERIC_WRITE, FILE_SHARE_READ, &sa, CREATE_NEW, 0, nullptr) };
        if (!log) throw std::runtime_error("Cannot create encoder log");
        STARTUPINFOW si{sizeof(si)};
        si.dwFlags = STARTF_USESTDHANDLES;
        si.hStdInput = readPipe.get();
        si.hStdError = si.hStdOutput = log.get();
        PROCESS_INFORMATION pi{};
        std::wstring args = L"ffmpeg -hide_banner -loglevel warning -nostdin -n -xerror -abort_on empty_output -f rawvideo -pixel_format bgra -video_size "
            + std::to_wstring(width) + L"x" + std::to_wstring(height) +
            L" -framerate 60 -i pipe:0 -f s16le -ar 48000 -ac 2 -i game.pcm -map 0:v -map 1:a"
            L" -vf scale=out_color_matrix=bt709:out_range=tv,format=yuv420p"
            L" -colorspace bt709 -color_trc bt709 -color_primaries bt709 -color_range tv"
            + options(codec) +
            L" -fps_mode passthrough -video_track_timescale 60000 -c:a aac -b:a 320k"
            L" video.partial.mp4";
        winrt::check_bool(CreateProcessW(ffmpeg, args.data(), nullptr, nullptr, TRUE, CREATE_NO_WINDOW,
            nullptr, nullptr, &si, &pi));
        CloseHandle(pi.hThread);
        process.attach(pi.hProcess);
    }
    void write(const std::vector<BYTE>& frame) {
        if (frame.size() != frameBytes) throw std::runtime_error("Invalid BGRA frame size");
        if (written % 8 == 0) checkRecordingSpace();
        DWORD done = 0;
        while (done < frame.size()) {
            DWORD n = 0;
            const auto chunk = static_cast<DWORD>(std::min<size_t>(256 * 1024, frame.size() - done));
            winrt::check_bool(WriteFile(input.get(), frame.data() + done, chunk, &n, nullptr));
            if (!n) throw std::runtime_error("Encoder stopped");
            done += n;
        }
        ++written;
    }
    void finish(int expected, const volatile LONG& command) {
        input.close();
        if (written != expected || !written) throw std::runtime_error("Incomplete capture");
        DWORD exitCode = 1;
        if (WaitForSingleObject(process.get(), 30000) != WAIT_OBJECT_0 ||
            !GetExitCodeProcess(process.get(), &exitCode) || exitCode)
            throw std::runtime_error("Encoder failed");
        if (command < 0) throw std::runtime_error("Cancelled before finalization");
        winrt::check_bool(MoveFileW(L"video.partial.mp4", L"video.mp4"));
        DeleteFileW(L"game.pcm");
    }
};
