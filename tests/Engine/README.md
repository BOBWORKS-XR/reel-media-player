# Playback checks

Run these checks in an interactive Windows x64 desktop session with the .NET 10 SDK and a working audio endpoint. They use the actual Reel engine and the same pinned LibVLC packages in an off-screen WinForms window. All test soundtracks are silent.

First follow [the fixture instructions](../Fixtures/README.md) to create and verify a dedicated local scratch directory called `fixture-run`. From the source root, run the matching groups.

```powershell
# Standard checks with every generated folder present
.\tests\Engine\run.ps1 -Scratch .\fixture-run

# Alternative for a run generated with just "files formats"
.\tests\Engine\run.ps1 -Scratch .\fixture-run -Groups files,formats

# Optional additional silent samples generated with FFmpeg on PATH
.\tests\Engine\run.ps1 -Scratch .\fixture-run -Groups extra
```

The runner builds into `engine-build` under the scratch directory and writes a timestamped trace to `reel-engine-<pid>.log` there. A successful run ends in `PASS`. Each wait allows up to 20 seconds for startup, media transitions or new frame counts. LibVLC may refresh Blu-ray timestamps and counters in bursts. The runner limits the test process to five minutes. Leave Windows audio controls unchanged while it runs, as it compares endpoint volume and mute before and during the test.

| Group | Checks |
| --- | --- |
| files | Rapid replacements, MP4 EOF, five pause/resume cycles plus a double tap, seek, chapters, speed, track switching, embedded and external subtitles, silent FLAC gain and mute against the native player, Windows endpoint comparison and bad-file handling |
| formats | Moving video and audio decode counters on the generated format matrix, including a Unicode filename |
| DVD | Two authored titles, chapters, paused seek and resume, active audio IDs after title changes |
| BluRay | BDMV opening, chapters, pause, seek and resumed frame counts |
| UHD-BD | HEVC Main 10 file and UHD BDMV folder |
| extra | ALAC, DTS, E-AC-3, MPEG-2 TS and Theora. Needs an FFmpeg build with the encoders listed in `run.ps1` |

The runner checks for an attached console and reopens fixtures for exclusive reading after stop. It uses only the generated inputs in the dedicated scratch directory. Keep personal files out of that directory. The hardware decoder is logged when LibVLC reports one. Software decoding can also pass. Physical-drive release, licensed playback of protected content, display HDR and audible output need separate testing.
