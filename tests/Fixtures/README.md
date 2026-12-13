# Reel media fixtures

`sundown.py` draws a moving sailboat, birds and water using geometry. Every soundtrack is digital silence. The scripts use local files only, with no optical drive access. Video decoders can be checked for motion, and the audio streams can be checked for decoding and selection. Audible output, protected discs, HDR and physical media remain separate tests.

## Reproduce

Use Python 3 with Pillow, plus `ffmpeg` and `ffprobe` on PATH. The original run used Python 3.13, Pillow 12.0.0 and FFmpeg 8.0.1 full with libx264, libx265, libbluray, libdvdread, libdvdnav and the additional audio and video encoders used by `generate.py`. The two disc authoring programs are only needed for their corresponding tests.

* [tsMuxer 2.7.0](https://github.com/justdan96/tsMuxer/releases/tag/2.7.0) provides the Windows x64 command-line executable. SHA-256 for `tsMuxer-2.7.0-win64.zip` is `e3cf117d2c6f01332188123641c63fe38ab9731ae7aa23645f6f9a261a7a301c`.
* [DVDStyler Portable 3.2.1](https://sourceforge.net/projects/portableapps/files/DVDStyler%20Portable/DVDStylerPortable_3.2.1.paf.exe/download) supplies dvdauthor 0.7.2. The archive SHA-256 is `cd52e3c2b7e475f9dcc84e9e4b25e4fd2e9f7753ba705c24fc8cbf0a4b32db82`. The test used 7-Zip to extract `dvdauthor.exe` and its supporting DLLs from `App/DVDStyler/bin`. No installation is required.

From the source root, use a **new scratch directory**. Generation writes intermediate files into the working directory and test media into its `media` subfolder. Set `TSMUXER` and `DVDAUTHOR` to the absolute paths of the executables, or put them in the scratch directory's `tools` subfolder with the supporting DLLs.

```powershell
$scripts = (Resolve-Path .\tests\Fixtures).Path
$scratch = New-Item -ItemType Directory -Path .\fixture-run
Push-Location $scratch
try {
    python -B "$scripts\generate.py"
    if ($LASTEXITCODE -ne 0) { throw 'Fixture generation failed' }
    python -B "$scripts\verify.py"
    if ($LASTEXITCODE -ne 0) { throw 'Fixture verification failed' }
} finally {
    Pop-Location
}
```

For files alone, append `files formats` to both Python commands. For a smaller subset, supply any of `files`, `BluRay`, `UHD-BD`, `DVD`, `formats` in that order. Generate `files` first because each other group uses `Sample.mp4`.

## Expected results

| Input | Check |
|---|---|
| Chapters.mkv | 92 s of H.264 with two audio tracks, SubRip and chapters at 0, 23, 46 and 69 s |
| Sample.mp4, Captions.srt | 12 s loop of H.264 with AAC, plus an external subtitle file |
| Silence.flac, Broken.mp4 | Audio-only decode and deliberate rejection of invalid input |
| DVD | Two PAL DVD-Video titles with dual AC-3 tracks. Title 1 lasts 72 s, title 2 lasts 24 s and has a different hue |
| BluRay | BD-ROM V2 folder with 1080p24 AVC, AC-3 and four chapter marks |
| UHD-BD, UHD.mkv | BD-ROM V3 folder and an MKV with 3840 × 2160p24 HEVC Main 10 and AC-3 |
| Formats | AV1, VP9, MPEG-4 Part 2, WMV2, MOV with an accented name and #, MPEG-TS, MP3, Vorbis, Opus, PCM and AAC |

Both BDMV titles last about 192 seconds to pass [FFmpeg 8's playlist length filter](https://github.com/FFmpeg/FFmpeg/blob/n8.0.1/libavformat/bluray.c#L28). The video is scaled from a 960 × 540 animation. The [tsMuxer Blu-ray modes](https://github.com/justdan96/tsMuxer/blob/master/docs/USAGE.md) author the indexes, playlists and streams. These folders exercise the disc paths without introducing commercial content.

`verify.py` uses FFprobe for metadata, then FFmpeg to decode four different video frames or one second of audio. The DVD test [opens each title through dvdvideo](https://ffmpeg.org/ffmpeg-formats.html#dvdvideo), and the Blu-ray checks use the `bluray:` protocol. These tests validate the fixtures independently of Reel.
