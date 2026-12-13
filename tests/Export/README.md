# Export tests

Run on Windows x64 with the .NET 10 SDK and a full FFmpeg build. Put `ffmpeg.exe` and `ffprobe.exe` in the same directory on PATH. The test run used FFmpeg 8.0.1 with libx264, AAC, the [dvdvideo demuxer](https://ffmpeg.org/ffmpeg-formats.html#dvdvideo), the [Blu-ray protocol](https://ffmpeg.org/ffmpeg-protocols.html#bluray) and the [setts bitstream filter](https://ffmpeg.org/ffmpeg-bitstream-filters.html#setts).

Generate the full [fixture set](../Fixtures/README.md) on a local fixed drive. From the repository root, run

```powershell
dotnet run --project tests/Export -c Release -- (Resolve-Path .\fixture-run\media).Path
```

The runner writes into a unique temporary directory and removes it on exit. The inputs consist of synthetic animation, silence, generated subtitles and locally authored disc structures. A one-second encrypted sample created during the test checks rejection.

| Input | Checks |
| --- | --- |
| Chapters.mkv | MKV retains H.264, both audio streams, SubRip and four chapters. MP4 contains H.264, both audio streams as AAC and four chapters. |
| MOV and FLAC | Unicode and punctuation in paths, MP4 video and audio-only output |
| DVD folder | Select the 24-second second title, preserve both audio tracks and two chapters in MKV and MP4 |
| BluRay and UHD-BD folders | Select playlist 00000, remux AVC or HEVC with AC-3, check duration and decode the beginning. FFmpeg 8.0.1 exposes no chapter markers for these playlists. |
| Invalid inputs | Reject malformed media, missing playlists, invalid titles, raw streams from DVD and Blu-ray folders, a protected folder and an encrypted file |
| Output | Reject pre-existing and competing files, cancel an active transcode and clean incomplete output. Check UNC path syntax without contacting a share. |

These tests do not exercise physical drives, network storage, stereoscopic encoding or audible output.
