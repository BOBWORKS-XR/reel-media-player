# Reel · Open-source media player for Windows

Reel plays local video, music, DVDs and compatible Blu-ray titles in a native Windows desktop app. Drag in an MKV, open a disc or queue a folder. The picture stays clear of ads and pop-ups, even on pause.

**[Download the Reel 1.4.0 installer for Windows x64](https://github.com/BOBWORKS-XR/reel-media-player/releases/download/v1.4.0/Reel-1.4.0-Setup-win-x64.exe)** · 69 MB · [Installer SHA-256](https://github.com/BOBWORKS-XR/reel-media-player/releases/download/v1.4.0/Reel-1.4.0-Setup-win-x64.exe.sha256)

[Portable ZIP](https://github.com/BOBWORKS-XR/reel-media-player/releases/download/v1.4.0/Reel-1.4.0-win-x64.zip) · [Website](https://bobworks-xr.github.io/reel-media-player/) · [Release notes](https://github.com/BOBWORKS-XR/reel-media-player/releases/tag/v1.4.0) · [Build from source](#build-from-source)

[![Reel fullscreen playing a sunset animation with the compact timeline, chapter controls and subtitles at the bottom](docs/assets/reel-fullscreen.png)](https://bobworks-xr.github.io/reel-media-player/)

## Get started

1. Run the Windows x64 installer. It includes the playback libraries and works offline. You can add a desktop shortcut during setup.
2. To open files in Reel by default, tick **Make Reel my default media player**. Select **Settings** when installation finishes and confirm the file types in Windows.
3. Open **Reel Media Player** from the Start menu. Read the [optional Blu-ray database notice](#optional-blu-ray-database) or select **Skip** to keep your current setup.
4. Press **Ctrl+O** to pick files or **Ctrl+D** for an optical drive. **Ctrl+Shift+O** opens a media folder, a DVD's `VIDEO_TS` folder or a Blu-ray's `BDMV` folder.

Both downloads are unsigned. You can play local media offline after setup. No registration, subscription or separate VLC installation is needed.

### Portable version

If you prefer the [portable ZIP](https://github.com/BOBWORKS-XR/reel-media-player/releases/download/v1.4.0/Reel-1.4.0-win-x64.zip), verify its [SHA-256 checksum](https://github.com/BOBWORKS-XR/reel-media-player/releases/download/v1.4.0/SHA256SUMS.txt), extract the whole ZIP to a writable folder and run **Reel.exe**. Select **Download and open** to fetch about 199 MB of playback libraries from NuGet and MSYS2. Reel checks the packages against pinned SHA-256 digests. Allow 500 MB of free space and use Windows `tar.exe` with Zstandard support. Keep the folder together when moving Reel.

## Playback

| Source | What you can do |
| --- | --- |
| Video | Play MKV, MP4, MOV, WebM, AVI and MPEG-TS, including 4K HEVC Main 10, H.264, VP9 and AV1. Reel requests hardware decoding when available. |
| Music | Play FLAC, WAV, MP3, AAC, ALAC, Vorbis and Opus. Drop a folder to queue its media files in natural filename order. |
| DVD and Blu-ray | Play compatible titles directly from a drive or complete disc folder. Choose titles, chapters, audio tracks and subtitles. Stop before changing discs. |
| Subtitles | Select embedded captions or drop an external subtitle file onto a video. |
| Fullscreen | Press **F**. Hover at the bottom center to show controls. Move away to hide them. **Esc** restores the window. |

**Disc compatibility.** Reel plays compatible unprotected Blu-ray and 4K UHD titles without MakeMKV. A fresh download alone cannot unlock AACS-protected movies. Those discs require a compatible drive and a working playback configuration for that title. Reel includes no commercial decryption license, keys or movie content. Reel skips interactive disc menus and declines physical DVDs reporting CSS or unreadable protection metadata. HDR passthrough and Dolby Vision have not been verified.

### Optional Blu-ray database

The full Windows build with the stock title reader offers a separate first-run choice after playback setup. **Skip** keeps your existing setup and never contacts FindVUK. You can reopen **Media → Disc database** at any time.

The [FindVUK Online Database](https://fvonline-db.bplaced.net/) is maintained by a third party. Use it only for discs you own where local law permits. After you acknowledge the notice and choose **Download database**, Reel requests the English archive directly over HTTPS. The request sends no disc identifiers or local configuration. FindVUK receives normal connection information such as your IP address. Coverage varies by disc edition.

Reel stores a private copy under `%LOCALAPPDATA%\Reel\FindVUK` for direct playback of protected physical Blu-ray titles. The standard reader uses it on the next open. **Disable database** stops checks and restores the default reader configuration on the next open. It leaves the downloaded file on this PC. Other players, export and the separate MakeMKV integration keep their own settings.

Startup updates run in the background at most once per 24 hours. Turn them off for manual updates or select **Check now**. The download has no verified publisher signature. Reel checks the connection, timestamp, archive size, structure, CRC and basic file format before switching copies. A failed transfer leaves the prior copy selected.

### When a disc takes a long time to start

Reel starts the playback engine in the background. The first launch on a writable local drive can take longer while Reel indexes the plugins. Open Disc shows the step in progress and the elapsed time. Press **Ctrl+S** to cancel. If you see **Releasing the drive**, Windows or the playback library is still finishing a read. Reel waits before trying that drive again.

Both Windows downloads include a Blu-ray title reader. On supported physical discs, it reads fresh data from the drive and keeps a single playback session open when you skip or seek. This lets VLC match the movie's timing and pause the source. It can help when playback starts but the picture breaks into blocks. If the reader cannot load, check the [Microsoft Visual C++ x64 runtime](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist?view=msvc-170).

The standard player does not require MakeMKV. A separate playback integration supports a verified, app-local MakeMKV 2.1.0 x64 runtime with a valid evaluation or license. Installing MakeMKV elsewhere does not activate that integration. Reel does not install or activate it, and export uses the standard libraries.

The drive can read a movie's chapters even if the player cannot unlock the video. AACS error `-2` means the standard reader found no usable configuration. Error `-10` means the reader cannot handle the disc's AACS version with the current configuration. Neither error indicates disc damage.

To start a file or disc at a specific time, pass one input to Reel. For example, `.\Reel.exe --start-at=00:12:34 --volume=50 film.mkv` starts a video at 12 minutes and 34 seconds with Reel at 50% volume. Disc playback starts at the nearest available seek point. Both options apply only to this launch and leave Windows volume unchanged.

The initial disc check has a 15-second limit. If a Blu-ray title opens without producing any playable tracks, Reel reports the problem after eight seconds. Other disc startup attempts have an overall 25-second limit, excluding pauses. These limits apply to the on-screen response. The drive can take longer to release. Reading the chapter list alone does not establish that the player can decode the movie.

Reel keeps the last disc startup report in `%LOCALAPPDATA%\Reel\disc-startup.log` on this computer. It includes stage timings, protection indicators and playback counters. It omits filenames, paths, movie titles, drive letters and raw library messages.

## Export

Press **Ctrl+S** to stop disc playback, then **Ctrl+E** to open **Media → Export**. Choose a local file, an optical drive or a complete unprotected disc folder. Choose a DVD title or Blu-ray playlist. Reel lists the longest Blu-ray playlists first and shows the runtime and chapter count so you can check the cut. Choose a new filename on your PC or network share. Existing files are preserved.

**For a 4K Blu-ray backup**, choose **Disc or folder**, select the drive and use **MKV · Original quality**. Reel tries the selected playlist through FFmpeg and the local playback libraries. It checks both the output duration and the primary video track duration against the playlist and rejects detected read errors before publishing the file. An optical drive can keep retrying a read after you press Cancel.

| Output | How it works | Optional tools |
| --- | --- | --- |
| **MKV** | Remux compatible video, audio and subtitles without re-encoding. Keep the original HEVC video and Blu-ray playlist chapters. | FFmpeg and FFprobe |
| **MP4** | Encode the first video track as 8-bit H.264 and audio as AAC. Subtitles are omitted. Use MKV for original HDR video. | FFmpeg and FFprobe |
| **3D MKV** | Decode both MVC views from a 3D Blu-ray playlist. Choose full or half side-by-side (SBS), or full or half over-under (OU, also called top-and-bottom). | bdtools 0.22.0 |

**Tools for export**

- For MKV and MP4, use a standalone [Windows FFmpeg build](https://ffmpeg.org/download.html#build-windows) with FFprobe, libx264 and AAC. DVD and Blu-ray inputs need the [dvdvideo demuxer](https://ffmpeg.org/ffmpeg-formats.html#dvdvideo) and [Blu-ray protocol](https://ffmpeg.org/ffmpeg-protocols.html#bluray) respectively. Put `ffmpeg.exe` and `ffprobe.exe` together beside Reel.exe or in one directory on PATH. When reading an AACS disc with tools on PATH, Reel temporarily stages both executables next to copies of its verified playback libraries. No MakeMKV installation is required.
- For 3D, download **bdtools_0.22.0_windows_amd64.zip** from [bdtools v0.22.0](https://github.com/brunoga/bdtools/releases/tag/v0.22.0) and extract `bdtools.exe` next to Reel.exe. Reel checks the executable digest and requires a real MVC dependent view. A 2D playlist won't produce a 3D file.
- Only export media you have permission to copy. For physical Blu-rays with AACS, MKV and MP4 export depends on a working reader, drive, playback configuration and readable disc. Reel supplies no disc keys. Full-length export of a protected UHD disc remains unverified. Protected folders, CSS DVDs, BD+ and protected 3D export are unsupported.
- Export tools are separate downloads. Physical 3D discs, full-length stereo conversion and network-share writes remain unverified. See [export tests](tests/Export/README.md) and [3D verification](tests/Stereo/README.md).

## Shortcuts

| Keys | Action |
| --- | --- |
| Ctrl+O / Ctrl+Shift+O / Ctrl+D | Open files / folder / disc |
| Ctrl+E / Ctrl+L | Export / queue |
| Space / Ctrl+S | Play or pause / stop and release |
| ← / → | Back or forward 30 seconds |
| Shift+← / Shift+→ | Back or forward 5 seconds |
| P / N / C | Previous chapter / next chapter / titles and chapters |
| A / V / Ctrl+T | Cycle audio / cycle subtitles / add subtitle |
| ↑ / ↓ / M | Volume up / down / mute Reel |
| F / F11 / Alt+Enter / Esc | Toggle fullscreen / Esc exits |
| F1 | Show keyboard shortcuts |

## Build from source

Use Windows x64, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), PowerShell 7 and a `tar.exe` with Zstandard support. The build downloads pinned playback packages and generates a local LibVLC plugin cache. Use an empty output directory.

```powershell
git clone https://github.com/BOBWORKS-XR/reel-media-player.git
Set-Location reel-media-player
./Build.ps1
./dist/Reel/Reel.exe
```

The basic build above uses VLC's built-in Blu-ray support. To include the additional title reader shipped in the Windows release, use the commands below. You also need Python 3.12 or newer and Visual Studio 18 with MSVC 14.51.36231 x64 and the C++ CMake tools. The [build script](tools/Build-TitleReader.ps1) downloads and verifies VideoLAN libbluray 1.5.0 and Meson. It checks the resulting DLL against the release hash.

```powershell
./Build.ps1 -WithTitleReader -Destination ./dist/Reader
./Package.ps1 -Published ./dist/Reader -RequireTitleReader
```

The release ZIP and SHA-256 checksum go in `dist`. The ZIP includes Reel, the self-contained .NET runtime, the verified reader DLL with its matching source archive and license notices. Running `./Package.ps1` on a basic build creates a separate ZIP marked `basic`. Both packages obtain the other playback libraries on first use. The [installer source](Reel/DependencyInstaller.cs) lists exact URLs, byte lengths and hashes.

### Build the offline Windows installer

After building `dist/Reader` with the title reader, use [NSIS 3.13](https://nsis.sourceforge.io/Download) and PowerShell 7 on Windows. The installer uses the same pinned packages restored by the build. If the compiler is on PATH you can omit `-MakeNSIS`.

```powershell
./Build-Installer.ps1 -MakeNSIS 'C:\Program Files (x86)\NSIS\makensis.exe'
```

The resulting `dist/Reel-1.4.0-Setup-win-x64.exe` and its SHA-256 file are separate from the portable ZIP. Setup includes the playback libraries, the title reader and its source, and the license notices. It excludes personal settings, the optional disc database and export tools.

Setup installs **Reel Media Player** for the current Windows user in `%LOCALAPPDATA%\Programs\Reel`. The desktop shortcut and **Make Reel my default media player** are optional. If you choose the latter, select **Settings** when installation finishes and confirm the file types you want in Windows. You can also search for Reel in **Settings → Apps → Default apps** at any time. [Microsoft documents the confirmation step](https://learn.microsoft.com/en-us/windows/apps/develop/windows-integration/default-apps-platform).

Uninstall through **Settings → Apps → Installed apps → Reel**. The uninstaller leaves your library and profile in place. For unattended setup, use `/S` or `/S /Desktop`. Silent setup never opens Settings or selects defaults.

To check installation, reinstallation, associations and removal in a clean Windows profile, run `./tests/Installer/Smoke.ps1 -Setup ./dist/Reel-1.4.0-Setup-win-x64.exe -Published ./dist/Reader`. This test installs and removes a real per-user copy and refuses to replace an existing installation.

## Test and contribute

Run `dotnet run --project tests/Optical -c Release` for drive notification and metadata tests using temporary structures. For playback, generate [original test media](tests/Fixtures/README.md), follow the [engine checks](tests/Engine/README.md) and run the [window tests](tests/Window/Run.ps1) after building.

```powershell
./tests/Window/Run.ps1 -Scratch ./fixture-run -Player ./dist/Reel/Reel.exe
dotnet run --project tests/Export -c Release -- (Resolve-Path ./fixture-run/media).Path
```

The window runner uses a private, non-input Windows desktop. It checks generated clips, pause and resume, seeking, track switching, fullscreen, export choices and file release. No physical disc is required.

[Report a problem](https://github.com/BOBWORKS-XR/reel-media-player/issues/new) with your Windows version, Reel version, input format, exact steps and expected result. Please keep private paths, movie files, keys and personal logs out of public issues.

## License

Reel is free software under [GNU GPL v3.0 or later](LICENSE). Built with C#, Windows Forms, [LibVLCSharp](https://code.videolan.org/videolan/LibVLCSharp) and [LibVLC](https://www.videolan.org/vlc/libvlc.html). See [third-party notices](Legal/NOTICE.txt).
