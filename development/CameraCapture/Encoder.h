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
    winrt::handle input, process;
    size_t frameBytes{};
    int written{};
    void start(const wchar_t* ffmpeg, UINT width, UINT height) {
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
            L" -c:v h264_nvenc -preset p5 -rc vbr -cq 16 -b:v 0"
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
