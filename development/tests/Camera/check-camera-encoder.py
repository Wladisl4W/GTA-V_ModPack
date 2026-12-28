"""Verify BT.709 video levels, frame order and timing from CameraEncoderTest."""
import json
from pathlib import Path
import subprocess
import sys


def verify(ffmpeg="ffmpeg", ffprobe="ffprobe"):
    video = "video.mp4"
    if Path("video.partial.mp4").exists() or Path("game.pcm").exists():
        raise ValueError("Unfinished encoder output")
    streams = json.loads(subprocess.check_output([
        ffprobe, "-v", "error", "-show_streams", "-of", "json", video
    ]))["streams"]
    v, a = streams
    if (v["codec_name"], v["width"], v["height"], v["pix_fmt"], v["color_range"],
        v["color_space"], v["avg_frame_rate"]) != (
            "h264", 2560, 1440, "yuv420p", "tv", "bt709", "60/1"):
        raise ValueError(v)
    if (a["codec_name"], a["channels"], a["sample_rate"]) != ("aac", 2, "48000") or (
            abs(float(a["duration"]) - 61 / 60) > 0.001):
        raise ValueError(a)
    pts = subprocess.check_output([
        ffprobe, "-v", "error", "-select_streams", "v:0", "-show_entries",
        "packet=pts,dts", "-of", "csv=p=0", video
    ], text=True).splitlines()
    # B frames can arrive in a different order than they are displayed.
    packets = [tuple(map(int, row.split(","))) for row in pts]
    if (v["time_base"] != "1/60000" or sorted(p for p, _ in packets) != [i*1000 for i in range(61)]
            or any(b[1] <= a[1] for a, b in zip(packets, packets[1:]))):
        raise ValueError("Non-sequential presentation or decoding timestamps")
    # Expected limited-range Y, Cb and Cr for the flat patches in the top row.
    bars = [(16,128,128), (23,128,128), (30,128,128), (43,128,128), (126,128,128),
            (235,128,128), (63,102,240), (173,42,26), (32,240,118)]
    with subprocess.Popen([
        ffmpeg, "-v", "error", "-xerror", "-i", video, "-pix_fmt", "yuv420p",
        "-f", "rawvideo", "-"
    ], stdout=subprocess.PIPE) as decoder:
        for i in range(61):
            marker = (round(16 + (i % 16) * 16 * 219 / 255), 128, 128)
            for c, width in enumerate((2560, 1280, 1280)):
                height = 1440 if c == 0 else 720
                plane = decoder.stdout.read(width * height)
                if len(plane) != width * height:
                    raise ValueError(f"Missing plane at frame {i}")
                for j, bar in enumerate(bars + [marker]):
                    offset = (64 if c == 0 else 32) * width + (2*j + 1) * width // 20
                    value = plane[offset]
                    if abs(value - bar[c]) > 3:
                        raise ValueError(f"Frame {i}, patch {j}, channel {c}: {value} vs {bar[c]}")
        if decoder.stdout.read(1) or decoder.wait():
            raise ValueError("Unexpected decoder output")
    print("PASS: 61 ordered frames, 2560x1440 at 60 fps, BT.709 limited YUV420, shadows, primaries, stereo AAC.")


if __name__ == "__main__":
    verify(*sys.argv[1:])
