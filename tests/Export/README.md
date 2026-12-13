# Export tests

Run on Windows x64 with the .NET 10 SDK and a full FFmpeg build. Put `ffmpeg.exe` and `ffprobe.exe` in the same directory on PATH. The missing-reader tests expect a clean test output directory without FFmpeg or optical libraries. The test run used FFmpeg 8.0.1 with libx264, AAC, the [dvdvideo demuxer](https://ffmpeg.org/ffmpeg-formats.html#dvdvideo), the [Blu-ray protocol](https://ffmpeg.org/ffmpeg-protocols.html#bluray) and the [setts bitstream filter](https://ffmpeg.org/ffmpeg-bitstream-filters.html#setts).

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
| BluRay and UHD-BD folders | Remux AVC or HEVC with AC-3 into MKV and export the AVC title to MP4 with AAC. Check playlist 00000 for a 192-second duration and chapters starting at 0, 48, 96 and 144 seconds. Decode the beginning of each output. |
| Damaged disc | On a disposable copy, test a 200-second playlist with a 192-second stream. Then restore the original playlist and truncate the stream to 2,146 blocks of 6,144 bytes. Verify both exports fail without publishing a movie. |
| Reader selection | Simulate physical Blu-ray eligibility, protected DVD metadata, unavailable tools and reader failure messages. Verify private paths stay out of user-facing diagnostics. |
| Invalid inputs | Reject malformed media, missing playlists, invalid titles, individual DVD and Blu-ray streams, marked disc folders including stereo, and an encrypted file |
| Output | Reject pre-existing and competing files, cancel an active transcode and clean incomplete output. Check UNC path syntax without contacting a share. |

The damaged fixture reproduces a failure in Reel 1.2.0. FFmpeg 8.0.1 exited successfully after reporting a read past the end of the stream, and Reel published a 47.959-second MKV from the 192-second playlist.

These tests do not exercise physical drives, protected disc playback, network storage, stereoscopic encoding or audible output.
