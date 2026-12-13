# Blu-ray 3D export checks

The test opens a nine-frame MVC conformance sample with generated audio and a separate generated 2D Blu-ray folder. It compares all four MKV layouts, checks that the left and right views differ and move, and exercises cancellation, protection markers, 2D rejection and file collisions. It does not open a physical drive.

Use Windows x64, the .NET 10 SDK and the following local test inputs.

1. Get `bdtools_0.22.0_windows_amd64.zip` from the [upstream release](https://github.com/brunoga/bdtools/releases/tag/v0.22.0). The archive SHA-256 is `16a60f5c33f28b70816edff2c73f8667f333f18cd911570c827b1e566609f903`. Extract `bdtools.exe` to an absolute directory on PATH outside the current working directory.
2. Put FFprobe and FFmpeg on PATH for independent inspection of the exported Matroska files.
3. Use the [upstream test folder](https://github.com/brunoga/bdtools/tree/911a158c919df2b59cae4413dc0217f2435f7add/testdata/bluray/folder) from the matching bdtools source. Keep its BDMV directory intact. The test checks the playlist and both video stream hashes before export.
4. Generate [Reel's test media](../Fixtures/README.md) on a local fixed drive. Run the following from the Reel repository root after changing the example fixture paths.

```powershell
dotnet run --project tests/Stereo -c Release -- C:\fixtures\bdtools\testdata\bluray\folder C:\fixtures\reel\media
```

The test writes temporary files under the current user's temporary directory and removes its own test folder on exit. The sample verifies two-view decoding and packing on a short source. Full-length timing, physical 3D discs and network destinations require separate testing.
