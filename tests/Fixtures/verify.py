"""Verify generated test inputs with FFmpeg, independently of the Reel player."""
import json
from pathlib import Path
import subprocess
import sys


def run(*args, expect_failure=False):
    p = subprocess.run(args, capture_output=True, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    if bool(p.returncode) != expect_failure:
        raise RuntimeError(f"{args} returned {p.returncode}\n{p.stderr.decode(errors='replace')}")
    return p.stdout.decode("utf-8")


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def check(source, codecs, length, size=None, chapters=None, opts=(), main10=False):
    path = source if source.startswith("bluray:") else "media/" + source
    probe = json.loads(run("ffprobe", "-v", "error", *opts, "-show_format", "-show_streams",
                           "-show_chapters", "-of", "json", path))
    tracks = probe["streams"]
    actual = [s["codec_name"] for s in tracks]
    duration = float(probe["format"]["duration"])
    require(actual == codecs.split(), f"Unexpected codecs on {source}: {actual}")
    require(abs(duration-length) < 0.5, f"Unexpected duration on {source}: {duration}")
    if chapters is not None:
        starts = [float(c["start_time"]) for c in probe["chapters"]]
        require(starts == chapters, f"Unexpected chapters on {source}: {starts}")
    if size:
        video = tracks[0]
        require((video["width"], video["height"]) == size, f"Unexpected dimensions on {source}")
        if main10:
            require(video["profile"] == "Main 10" and video["pix_fmt"] == "yuv420p10le",
                    f"Expected Main 10 on {source}")
        frames = run("ffmpeg", "-nostdin", "-v", "error", "-threads", "3", *opts,
                     "-i", path, "-t", "2", "-map", "0:v:0", "-vf", "fps=2,scale=320:180",
                     "-filter_threads", "2", "-f", "framemd5", "-")
        sums = {line.split(",")[-1].strip() for line in frames.splitlines() if line.startswith("0,")}
        require(len(sums) == 4, f"Expected four distinct frames on {source}, got {len(sums)}")
    else:
        audio = run("ffmpeg", "-nostdin", "-v", "error", *opts, "-i", path, "-t", "1",
                    "-map", "0:a:0", "-f", "framemd5", "-")
        require(any(line.startswith("0,") for line in audio.splitlines()), f"No audio on {source}")
    print(f"PASS {source} {' '.join(opts)} {duration:g}s {' '.join(actual)}")


def check_bd(kind):
    uhd = kind == "UHD-BD"
    play = Path("media", kind, "BDMV/PLAYLIST/00000.mpls").read_bytes()
    require(play[:8] == (b"MPLS0300" if uhd else b"MPLS0200"), f"Unexpected {kind} MPLS header")
    marks_offset = int.from_bytes(play[12:16], "big")
    marks = int.from_bytes(play[marks_offset+4:marks_offset+6], "big")
    require(marks == 4, f"Expected four {kind} marks, got {marks}")
    check("bluray:media/"+kind, "hevc ac3" if uhd else "h264 ac3", 192,
          (3840, 2160) if uhd else (1920, 1080), main10=uhd)


if __name__ == "__main__":
    for action in sys.argv[1:] or ["files", "BluRay", "UHD-BD", "DVD", "formats"]:
        if action == "files":
            check("Chapters.mkv", "h264 aac ac3 subrip", 92, (960, 540), [0, 23, 46, 69])
            check("Sample.mp4", "h264 aac", 12, (960, 540))
            check("Silence.flac", "flac", 64)
            require(Path("media/Broken.mp4").is_file(), "Missing error fixture")
            run("ffprobe", "-v", "error", "media/Broken.mp4", expect_failure=True)
            print("PASS Broken.mp4 rejected")
        elif action in ("BluRay", "UHD-BD"):
            check_bd(action)
            if action == "UHD-BD":
                check("UHD.mkv", "hevc ac3", 72, (3840, 2160), main10=True)
        elif action == "DVD":
            check("DVD", "mpeg2video ac3 ac3", 72, (720, 576), [0, 24, 48], ("-f", "dvdvideo", "-title", "1"))
            check("DVD", "mpeg2video ac3 ac3", 24, (720, 576), [0, 12], ("-f", "dvdvideo", "-title", "2"))
        elif action == "formats":
            for name, codecs in [("AV1.mkv", "av1 aac"), ("VP9.webm", "vp9 opus"),
                                 ("MPEG4.avi", "mpeg4 mp3"), ("Windows.wmv", "wmv2 wmav2")]:
                check("Formats/"+name, codecs, 12, (640, 360))
            for name in ("Café #1.mov", "Broadcast.ts"):
                check("Formats/"+name, "h264 aac", 12, (960, 540))
            for ext, codec in [("mp3", "mp3"), ("ogg", "vorbis"), ("opus", "opus"),
                               ("wav", "pcm_s16le"), ("m4a", "aac")]:
                check("Formats/Audio."+ext, codec, 12)
        else:
            raise ValueError(action)
