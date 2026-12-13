"""Generate Reel's synthetic fixtures. Run from a dedicated scratch directory."""
from pathlib import Path
import os
import shutil
import subprocess
import sys

from sundown import frame_source


def command(*args, stdin=None):
    p = subprocess.Popen([str(arg) for arg in args], stdin=subprocess.PIPE if stdin is not None else None,
                         creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    with p:
        if stdin is not None:
            for frame in stdin:
                p.stdin.write(frame.tobytes())
            p.stdin.close()
        if p.wait() != 0:
            raise RuntimeError(f"Command failed: {args}")


def ff(*args, stdin=None):
    command("ffmpeg", "-hide_banner", "-loglevel", "error", "-filter_threads", "2",
            "-y", *args, stdin=stdin)


media = Path("media")
media.mkdir(exist_ok=True)
silence = ["-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo"]
loop = ["-stream_loop", "-1", "-i", "media/Sample.mp4"]


def files():
    (media / "Broken.mp4").write_bytes(b"Reel test fixture: deliberately invalid data.\n")
    (media / "Captions.srt").write_text(
        "1\n00:00:00,250 --> 00:00:10,950\nThe boat drifts on the water.\n\n"
        "2\n00:00:14,000 --> 00:00:28,000\nAbove us, a flock of birds.\n\n"
        "3\n00:00:32,000 --> 00:00:44,000\nLight falls across the lake.\n\n"
        "4\n00:00:46,000 --> 00:01:09,000\nStill drifting.\n\n"
        "5\n00:01:13,000 --> 00:01:31,000\nThe last crossing.\n", encoding="utf-8")
    Path("markers.ffmeta").write_text(";FFMETADATA1\ntitle=Sundown\n"+"".join(
        f"[CHAPTER]\nTIMEBASE=1/1000\nSTART={i*23000}\nEND={(i+1)*23000}\ntitle={title}\n"
        for i, title in enumerate(["Launch", "Open water", "Flight", "Return"])), encoding="utf-8")
    ff("-f", "rawvideo", "-pix_fmt", "rgb24", "-s:v", "960x540", "-r", "24", "-i", "-",
       *silence, "-t", "12", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-preset", "veryfast",
       "-crf", "15", "-g", "24", "-threads", "3", "-c:a", "aac", "-b:a", "96k",
       "-movflags", "+faststart", media / "Sample.mp4", stdin=frame_source())
    ff(*loop, *silence, "-i", media / "Captions.srt", "-i", "markers.ffmeta",
       "-map", "0:v", "-map", "1:a", "-map", "1:a", "-map", "2:s", "-map_metadata", "3",
       "-map_chapters", "3", "-t", "92", "-c:v", "copy", "-c:a:0", "aac",
       "-c:a:1", "ac3", "-b:a:1", "192k", "-c:s", "srt",
       "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=deu",
       "-metadata:s:a:0", "title=English", "-metadata:s:a:1", "title=German",
       "-metadata:s:s:0", "language=eng", "-metadata:s:s:0", "title=English",
       "-disposition:s:0", "0", media / "Chapters.mkv")
    ff(*silence, "-t", "64", "-c:a", "flac", "-metadata", "title=Still Water", media / "Silence.flac")
    print("Ordinary files ready.", flush=True)


def encode(kind):
    # 192 seconds passes FFmpeg 8's 180 second Blu-ray playlist filter.
    uhd = kind == "UHD-BD"
    raw = Path("short.hevc" if uhd else "short.h264")
    opts = ["-vf", "scale=3840:2160", "-pix_fmt", "yuv420p10le", "-c:v", "libx265",
            "-preset", "ultrafast", "-crf", "20", "-x265-params",
            "pools=3:frame-threads=2:repeat-headers=1:aud=1:keyint=24:scenecut=0:open-gop=0:"
            "level-idc=5.1:vbv-maxrate=40000:vbv-bufsize=40000:log-level=error"] if uhd else [
            "-vf", "scale=1920:1080", "-pix_fmt", "yuv420p", "-c:v", "libx264",
            "-preset", "veryfast", "-crf", "18", "-profile:v", "high", "-level:v", "4.1",
            "-x264-params", "bluray-compat=1:aud=1:keyint=24:scenecut=0:open-gop=0:"
            "vbv-maxrate=30000:vbv-bufsize=30000"]
    ff("-i", media / "Sample.mp4", "-an", *opts, "-threads", "3", raw)
    author_bd(kind)


def author_bd(kind):
    uhd = kind == "UHD-BD"
    raw = Path("short.hevc" if uhd else "short.h264")
    with Path("loop"+raw.suffix).open("wb") as target:
        for _ in range(16):
            with raw.open("rb") as src:
                shutil.copyfileobj(src, target)
    ff(*silence, "-t", "192", "-c:a", "ac3", "-b:a", "192k", "silent.ac3")
    meta = Path(kind + ".meta")
    opt = "--blu-ray-v3" if uhd else "--blu-ray"
    track = ("V_MPEGH/ISO/HEVC, loop.hevc, fps=24" if uhd
             else "V_MPEG4/ISO/AVC, loop.h264, fps=24, insertSEI, contSPS")
    meta.write_text(f"MUXOPT {opt} --vbr --custom-chapters="
                    "00:00:00.000;00:00:48.000;00:01:36.000;00:02:24.000\n"
                    f"{track}\nA_AC3, silent.ac3, lang=eng\n", encoding="utf-8")
    command(os.environ.get("TSMUXER", "tools/tsMuxeR.exe"), meta, media / kind)
    if uhd:
        ff("-i", media / kind / "BDMV/STREAM/00000.m2ts",
           "-map", "0:v:0", "-map", "0:a:0", "-c", "copy", "-t", "72", media / "UHD.mkv")


def dvd():
    if (media / "DVD/VIDEO_TS").exists():
        raise FileExistsError("Use a fresh scratch directory to author a DVD.")
    for title, duration, effect in [(1, 72, "null"), (2, 24, "hue=h=150")]:
        ff(*loop, *silence, "-map", "0:v", "-map", "1:a", "-map", "1:a",
           "-t", str(duration), "-target", "pal-dvd", "-aspect", "16:9",
           "-vf", effect+",fps=25,scale=720:576,setsar=64/45", "-b:v", "2200k",
           "-b:a", "192k", "-threads", "3", f"title{title}.mpg")
    Path("disc.xml").write_text(
        '<dvdauthor dest="media/DVD" format="pal">\n'
        '  <vmgm/>\n'
        '  <titleset><titles>\n'
        '    <video format="pal" aspect="16:9"/>\n'
        '    <audio format="ac3" lang="en"/>\n'
        '    <audio format="ac3" lang="de"/>\n'
        '    <pgc><vob file="title1.mpg" chapters="0,24,48"/></pgc>\n'
        '    <pgc><vob file="title2.mpg" chapters="0,12"/></pgc>\n'
        '  </titles></titleset>\n'
        '</dvdauthor>\n', encoding="utf-8")
    command(os.environ.get("DVDAUTHOR", "tools/dvdauthor.exe"), "-x", "disc.xml")


def formats():
    extra = media / "Formats"
    extra.mkdir(exist_ok=True)
    videos = [
        ("AV1.mkv", "libaom-av1", "aac", ["-cpu-used", "8", "-crf", "32"]),
        ("VP9.webm", "libvpx-vp9", "libopus", ["-deadline", "realtime", "-cpu-used", "7"]),
        ("MPEG4.avi", "mpeg4", "libmp3lame", ["-q:v", "4"]),
        ("Windows.wmv", "wmv2", "wmav2", ["-b:v", "1400k"]),
    ]
    for name, codec, audio, opts in videos:
        ff("-i", media / "Sample.mp4", "-vf", "scale=640:360", "-c:v", codec, *opts,
           "-threads", "3", "-c:a", audio, extra / name)
    for name in ("Café #1.mov", "Broadcast.ts"):
        ff("-i", media / "Sample.mp4", "-c", "copy", extra / name)
    for name, codec in [("Audio.mp3", "libmp3lame"), ("Audio.ogg", "libvorbis"),
                        ("Audio.opus", "libopus"), ("Audio.wav", "pcm_s16le"), ("Audio.m4a", "aac")]:
        ff(*silence, "-t", "12", "-c:a", codec, extra / name)


if __name__ == "__main__":
    actions = sys.argv[1:] or ["files", "BluRay", "UHD-BD", "DVD", "formats"]
    for action in actions:
        if action == "files":
            files()
        elif action in ("BluRay", "UHD-BD"):
            encode(action)
        elif action == "DVD":
            dvd()
        elif action == "formats":
            formats()
        else:
            raise ValueError(action)
