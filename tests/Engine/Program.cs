using System.Diagnostics;
using System.Runtime.InteropServices;
using Reel.Optical;
using Reel.Playback;

internal sealed class ProbeWindow : Form
{
    [DllImport("kernel32")]
    private static extern IntPtr GetConsoleWindow();

    protected override bool ShowWithoutActivation => true;
    private static readonly Stopwatch Watch = Stopwatch.StartNew();
    private static readonly object Gate = new();
    private static readonly string LogPath = $"reel-engine-{Environment.ProcessId}.log";

    private static void Log(string text)
    {
        lock (Gate) File.AppendAllText(LogPath, $"{Watch.Elapsed.TotalSeconds,7:0.000} {text}{Environment.NewLine}");
    }

    [STAThread]
    private static int Main(string[] groups)
    {
        ApplicationConfiguration.Initialize();
        int samples = 0, consoles = 0, result = 1;
        using var timer = new System.Threading.Timer(_ =>
        {
            Interlocked.Increment(ref samples);
            if (GetConsoleWindow() != IntPtr.Zero) Interlocked.Increment(ref consoles);
        }, null, 0, 10);
        using var window = new ProbeWindow
        {
            Width = 480, Height = 300, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Location = new Point(-16000, -16000), FormBorderStyle = FormBorderStyle.None
        };
        var video = new Panel { Dock = DockStyle.Fill, Enabled = false };
        window.Controls.Add(video);
        window.Shown += async (_, _) =>
        {
            try
            {
                var media = Path.GetFullPath("media");
                if (new DriveInfo(media).DriveType != DriveType.Fixed ||
                    File.GetAttributes(media).HasFlag(FileAttributes.ReparsePoint) ||
                    File.ReadAllText(Path.Combine(media, "Broken.mp4")).Trim() != "Reel test fixture: deliberately invalid data.")
                    throw new Exception("Use the fixture generator in a clean local scratch directory.");
                var volume = new VolumeProbe();
                var player = new Player(video.Handle, Log);
                try
                {
                    player.SetMute(true);
                    await new EngineChecks(player, volume, media, Log).Run(groups);
                }
                finally { await player.CloseAsync(); }
                volume.CheckEndpoint();
                Log($"Windows endpoint volume and mute unchanged. Console samples {samples}, attached {consoles}.");
                if (consoles != 0) throw new Exception("Console attached to WinExe.");
                result = 0;
                Log("PASS");
            }
            catch (Exception ex) { Log($"FAIL {ex}"); }
            finally { window.Close(); }
        };
        Application.Run(window);
        return result;
    }
}

internal sealed class EngineChecks(Player player, VolumeProbe volume, string root, Action<string> log)
{
    private string Fixture(string name)
    {
        var path = Path.Combine(root, name);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new Exception("Test inputs must be local generated files.");
        return path;
    }

    public async Task Run(string[] groups)
    {
        foreach (var group in groups)
        {
            log($"Testing {group}");
            switch (group)
            {
                case "files":
                    await Replacements();
                    await Controls();
                    await Audio();
                    player.Open(Fixture("Broken.mp4"));
                    await Wait(s => s.Status == "Error" && !string.IsNullOrWhiteSpace(s.Error));
                    break;
                case "formats":
                    foreach (var name in new[] { "Audio.mp3", "Audio.ogg", "Audio.opus", "Audio.wav", "Audio.m4a",
                        "AV1.mkv", "VP9.webm", "MPEG4.avi", "Windows.wmv", "Café #1.mov", "Broadcast.ts" })
                        await Format(Path.Combine("Formats", name), name.StartsWith("Audio."));
                    break;
                case "extra":
                    foreach (var name in new[] { "alac.m4a", "dts.mkv", "eac3.mkv", "mpeg2.ts", "theora.ogv" })
                        await Format(Path.Combine("Extra", name), name == "alac.m4a");
                    break;
                case "UHD-BD":
                    await Format("UHD.mkv", false);
                    await Disc(group);
                    break;
                case "DVD" or "BluRay":
                    await Disc(group);
                    break;
                default: throw new ArgumentException("Unknown test group.");
            }
        }
    }

    private async Task<PlaybackState> Wait(Func<PlaybackState, bool> condition, int timeoutMs = 20000)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < timeoutMs)
        {
            var s = player.Snapshot();
            if (condition(s))
            {
                log($"{s.Status} t={s.Time}/{s.Length} title={s.Title} chapter={s.Chapter} audio={s.Audio} " +
                    $"sub={s.Subtitle} decoded audio={s.DecodedAudio} video={s.DecodedVideo} displayed={s.DisplayedPictures}");
                return s;
            }
            if (s.Status == "Error") throw new Exception(s.Error);
            await Task.Delay(25);
        }
        throw new TimeoutException(System.Text.Json.JsonSerializer.Serialize(player.Snapshot()));
    }

    private async Task Stop()
    {
        player.Stop();
        await Wait(s => s.Status == "Stopped");
    }

    private void ExclusiveRead(string file)
    {
        using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
        log($"Released {Path.GetRelativePath(root, file)}");
    }

    private async Task Replacements()
    {
        player.Open(Fixture("Sample.mp4"));
        await Task.Delay(20);
        player.Stop();
        player.Open(Fixture("Chapters.mkv"));
        await Wait(s => s.Status == "Playing" && s.Length > 90000 && s.DisplayedPictures > 5);
        for (int i = 0; i < 30; i++)
        {
            player.Open(Fixture("Broken.mp4"));
            player.Open(Fixture("Silence.flac"));
            player.Stop();
        }
        player.Open(Fixture("Sample.mp4"));
        player.AddSubtitle(Fixture("Captions.srt"));
        await Wait(s => s.Status == "Playing" && s.Length == 12000 && s.DisplayedPictures > 4 && s.Subtitle >= 0);
        player.Seek(11400);
        await Wait(s => s.Status == "Ended");
        ExclusiveRead(Fixture("Sample.mp4"));
    }

    private async Task Controls()
    {
        player.Open(Fixture("Chapters.mkv"));
        var start = await Wait(s => s.Status == "Playing" && s.Time > 250 && s.DisplayedPictures > 5 &&
            s.AudioTracks.Count(x => x.Id >= 0) == 2 && s.Chapters.Count == 4 && s.SubtitleTracks.Count >= 2);
        for (int i = 0; i < 5; i++)
        {
            player.TogglePause();
            var paused = await Wait(s => s.Status == "Paused");
            await Task.Delay(300);
            if (player.Snapshot().Time != paused.Time) throw new Exception("Time moved while paused.");
            player.TogglePause();
            await Wait(s => s.Status == "Playing" && s.Time > paused.Time);
        }
        player.TogglePause();
        player.TogglePause();
        await Task.Delay(500);
        await Wait(s => s.Status == "Playing");
        player.Seek(35000);
        await Wait(s => s.Time >= 34500);
        int audio = start.AudioTracks.Last(x => x.Id >= 0 && x.Id != start.Audio).Id;
        player.SelectAudio(audio);
        await Wait(s => s.Audio == audio);
        int sub = start.SubtitleTracks.First(x => x.Id >= 0).Id;
        player.SelectSubtitle(sub);
        await Wait(s => s.Subtitle == sub);
        player.SelectSubtitle(-1);
        await Wait(s => s.Subtitle == -1);
        player.AddSubtitle(Fixture("Captions.srt"));
        await Wait(s => s.Subtitle >= 0 && s.Subtitle != sub);
        player.SelectChapter(3);
        await Wait(s => s.Chapter == 3 && s.Time >= 68000);
        player.SetRate(1.5f);
        await Wait(s => Math.Abs(s.Rate - 1.5) < .01);
        await Stop();
        ExclusiveRead(Fixture("Chapters.mkv"));
    }

    private async Task Audio()
    {
        player.Open(Fixture("Silence.flac"));
        await Wait(s => s.Status == "Playing" && s.DecodedAudio > 10 && !s.HasVideo);
        foreach (var (gain, muted) in new[] { (100, true), (33, true), (33, false), (71, false), (71, true) })
        {
            player.SetVolume(gain);
            player.SetMute(muted);
            await Wait(s => s.Volume == gain && s.Muted == muted);
            volume.CheckPlayer(player);
            log($"Verified native gain {gain}, mute {muted}, endpoint unchanged.");
        }
        await Stop();
        ExclusiveRead(Fixture("Silence.flac"));
    }

    private async Task Format(string name, bool audioOnly)
    {
        var path = Fixture(name);
        log($"Testing {name}");
        player.Open(path);
        var first = await Wait(s => s.Status == "Playing" && s.Time > 150 && s.DecodedAudio > 4 &&
            (audioOnly ? !s.HasVideo : s.DisplayedPictures > 2));
        await Wait(s => s.Time > first.Time + 150 && s.DecodedAudio > first.DecodedAudio &&
            (audioOnly || s.DisplayedPictures > first.DisplayedPictures + 2));
        await Stop();
        ExclusiveRead(path);
    }

    private async Task Disc(string name)
    {
        var folder = Fixture(name);
        var disc = Discs.Probe(folder);
        if (disc.IsPhysical || disc.HasProtectionIndicators || string.IsNullOrEmpty(disc.Mrl))
            throw new Exception("Expected an unprotected synthetic folder.");
        player.Open(disc.Mrl, disc.Options);
        await Wait(s => s.Status == "Playing" && s.DecodedAudio > 4 && s.DisplayedPictures > 12 &&
            s.Titles.Count == (name == "DVD" ? 2 : 1) && s.Chapters.Count == (name == "DVD" ? 3 : 4));
        player.TogglePause();
        await Wait(s => s.Status == "Paused");
        player.Seek(35000);
        var during = await Wait(s => s.Status == "Paused" && s.Time > 30000);
        player.TogglePause();
        var resumed = await Wait(s => s.Status == "Playing" && s.Time > 30000 &&
            s.DisplayedPictures > during.DisplayedPictures + 10 && s.DecodedAudio > during.DecodedAudio);
        player.SelectChapter(2);
        var chapter = await Wait(s => s.Chapter == 2 && s.DisplayedPictures > resumed.DisplayedPictures + 12);
        if (name == "DVD")
        {
            player.SelectTitle(1);
            var second = await Wait(s => s.Title == 1 && s.Length == 24000 && s.Chapters.Count == 2 &&
                s.DisplayedPictures > chapter.DisplayedPictures + 12);
            player.SelectTitle(0);
            var first = await Wait(s => s.Title == 0 && s.Length == 72000 && s.Chapters.Count == 3 &&
                s.DisplayedPictures > second.DisplayedPictures + 10);
            int audio = first.AudioTracks.Last(x => x.Id >= 0 && x.Id != first.Audio).Id;
            player.SelectAudio(audio);
            await Wait(s => s.Audio == audio && s.DecodedAudio > first.DecodedAudio + 20);
        }
        await Stop();
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(folder, "*", options)) ExclusiveRead(file);
    }
}
