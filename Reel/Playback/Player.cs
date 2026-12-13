using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;

namespace Reel.Playback;

/// <summary>
/// Single-owner LibVLC host. Commands and polling run on a worker because libvlc 3
/// joins its input threads synchronously on stop. Native callbacks only set flags.
/// The UI must keep its video HWND alive until CloseAsync completes.
/// </summary>
public sealed class Player : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly Action<string> _log;
    private readonly BlockingCollection<Action> _queue = new();
    private readonly object _gate = new();
    private readonly Task _worker;
    private int _requested;
    private volatile PlaybackState _snapshot = new();
    // Stop requests are asynchronous. Keep the drive busy until the native
    // reader has actually let go, including after an early error notification.
    private sealed record DriveUse(string Root,TaskCompletionSource Done);
    private volatile DriveUse? _drive;
    internal string? ActiveDrive => _drive?.Root;
    internal Task DriveReleased(string root) =>
        _drive is {} use && string.Equals(root,use.Root,StringComparison.OrdinalIgnoreCase)
            ? use.Done.Task : Task.CompletedTask;

    // Worker-owned fields.
    private LibVLC? _vlc;
    private MediaPlayer? _player;
    private Media? _media;
    private DiscInput? _discInput;
    internal Func<string?>? DatabasePath { get; init; }
    // A direct disc seek reopens VLC on the same playlist. Keep only the
    // user's explicit choices, even if another seek precedes track discovery.
    private sealed class TitleChoices
    {
        public int? Audio, Subtitle;
        public float? Rate;
        public readonly List<string> External = [];
        public bool RestoreAudio, RestoreSubtitle;
    }
    private TitleChoices? _titleChoices;
    private int _generation;
    private int _volume = 100;
    private bool _muted;
    private bool _pauseRequested, _pausePending;
    private string _kind = "file";
    private PlaybackState _current = new();
#if REEL_QA
    private uint pictureWidth, pictureHeight;
#endif

    // A fresh object per input keeps old callbacks away from the next title.
    private sealed class Signals(int generation, bool bluRay)
    {
        public readonly int Generation = generation;
        public readonly bool BluRay = bluRay;
        public volatile bool UsesAacs;
        public volatile bool Failed;
        public volatile string? Decoder;
        public volatile string? Hint;
        public int Refresh = 1;
    }

    private volatile Signals? _signals;

    public Player(IntPtr hwnd, Action<string> log)
    {
        if (hwnd == IntPtr.Zero) throw new ArgumentException("A video window handle is required.", nameof(hwnd));
        _hwnd = hwnd;
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _worker = Task.Factory.StartNew(Run, CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    public PlaybackState Snapshot()
    {
        var state = _snapshot;
        var signals = _signals;
        // A native poll can block on optical I/O. Let the UI see a new error
        // without waiting for the worker or carrying it into the next input.
        if (signals == null || !signals.BluRay || signals.Generation != Volatile.Read(ref _requested) ||
            state.DisplayedPictures > 0 || state.Status is "Stopped" or "Ended" or "Error") return state;
        var hint = signals.Hint;
        bool aacs = signals.UsesAacs;
        return state.StartupHint == hint && state.UsesAacs == aacs ? state :
            state with { StartupHint = hint, UsesAacs = aacs };
    }

    public bool EngineReady => Volatile.Read(ref _vlc) != null;

    // Overlap native plugin discovery with an explicit drive probe. No media
    // access or state change here. Open still owns reporting startup failures.
    public void Prepare()
    {
        lock (_gate)
        {
            if (_queue.IsAddingCompleted) return;
            _queue.Add(() =>
            {
                if (_vlc != null || _queue.IsAddingCompleted) return;
                try { _vlc = Initialize(); }
                catch (Exception ex) { Log($"LibVLC preparation failed ({ex.GetType().Name})."); }
            });
        }
    }

    public void Open(string source, string[]? options = null, string? opticalRoot = null,
        bool freshTitle = false, int startSeconds = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        string[] copy = options?.ToArray() ?? [];
        Replace("Opening", () =>
        {
            if (opticalRoot != null)
                _drive = new DriveUse(opticalRoot,new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            if (_generation == Volatile.Read(ref _requested)) Start(source, copy, freshTitle ? opticalRoot : null, startSeconds);
        });
    }

    public void Stop() => Replace(null, () => Publish(Blank("Stopped")));

    private void Replace(string? pending, Action start)
    {
        lock (_gate)
        {
            if (_queue.IsAddingCompleted) return;
            int request = ++_requested;
            if (pending != null)
                _snapshot = new() { Status = pending, Volume = _snapshot.Volume, Muted = _snapshot.Muted };
            _queue.Add(() =>
            {
                if (request != Volatile.Read(ref _requested)) return;
                _generation = request;
                Release();
                if (request == Volatile.Read(ref _requested)) start();
            });
        }
    }

    private void WithInput(Action<MediaPlayer> command)
    {
        lock (_gate)
        {
            if (_queue.IsAddingCompleted) return;
            int request = _requested;
            _queue.Add(() =>
            {
                if (request == Volatile.Read(ref _requested) && _player is { } player)
                    command(player);
            });
        }
    }

    public void TogglePause() => WithInput(p =>
    {
        // Native Pause() toggles from asynchronous state. Keep the requested
        // value so that two fast presses also produce two transitions.
        _pauseRequested = !_pauseRequested;
        _pausePending = true;
        ApplyPause(p);
    });

    private void ApplyPause(MediaPlayer p)
    {
        // libvlc 3 stops the input if told to pause a non-pausable stream.
        if (!_pausePending || !p.CanPause) return;
        p.SetPause(_pauseRequested);
        _pausePending = false;
    }

    public void Seek(long ms) => WithInput(p =>
    {
        if (_discInput != null) MoveTitle(Math.Max(0, ms));
        else if (p.IsSeekable) p.Time = Math.Max(0, ms);
    });

    public void SetVolume(int percent) => AudioSetting(() =>
    {
        _volume = Math.Clamp(percent, 0, 100);
        if (_player != null) _player.Volume = _volume;
    });

    public void SetMute(bool muted) => AudioSetting(() =>
    {
        _muted = muted;
        if (_player != null) _player.Mute = muted;
    });

    private void AudioSetting(Action change)
    {
        lock (_gate)
        {
            if (_queue.IsAddingCompleted) return;
            _queue.Add(() =>
            {
                change();
                Publish(_current with { Volume = _volume, Muted = _muted });
            });
        }
    }

    public void SelectAudio(int id) => WithInput(p =>
    {
        if (!p.SetAudioTrack(id)) Log($"Audio track {id} unavailable.");
        else if (_titleChoices is {} choices)
        {
            choices.Audio = id;
            choices.RestoreAudio = false;
        }
    });

    public void SelectSubtitle(int id) => WithInput(p =>
    {
        if (!p.SetSpu(id)) Log($"Subtitle track {id} unavailable.");
        else if (_titleChoices is {} choices)
        {
            choices.Subtitle = id;
            choices.RestoreSubtitle = false;
        }
    });

    public void SelectChapter(int id) => WithInput(p =>
    {
        if (_discInput is {} input && id >= 0 && id < input.Chapters.Length) MoveTitle(input.Chapters[id].Offset);
        else if (id >= 0 && id < p.ChapterCount) p.Chapter = id;
    });

    public void SelectTitle(int id) => WithInput(p =>
    {
        if (_discInput is {} input && id >= 0 && id < input.Titles.Length) MoveTitle(0,id);
        else if (id >= 0 && id < p.TitleCount) p.Title = id;
    });

    public void SetRate(float rate) => WithInput(p =>
    {
        if (!float.IsFinite(rate) || rate <= 0) return;
        if (p.SetRate(rate) != 0) Log("The current input rejected the playback speed.");
        else if (_titleChoices is {} choices) choices.Rate = rate;
    });

    public void AddSubtitle(string path) => WithInput(p =>
    {
        if (!File.Exists(path)) { Log("Subtitle file could not be loaded."); return; }
        string uri = new Uri(Path.GetFullPath(path)).AbsoluteUri;
        if (!p.AddSlave(MediaSlaveType.Subtitle, uri, true)) Log("Subtitle file could not be loaded.");
        else if (_titleChoices is {} choices)
        {
            choices.External.Add(uri);
            choices.Subtitle = null; // AddSlave selected the most recent external file.
            choices.RestoreSubtitle = false;
        }
    });

    private void Run()
    {
        try
        {
            while (!_queue.IsCompleted)
            {
                try
                {
                    if (_queue.TryTake(out var command, _player == null ? Timeout.Infinite : 100))
                        command();
                    if (_player != null && _queue.Count == 0 &&
                        _generation == Volatile.Read(ref _requested))
                        Poll();
                }
                catch (Exception ex)
                {
                    Log($"Playback exception: {ex.GetType().Name} in {ex.TargetSite?.Name}.");
                    Finish("Error", _vlc == null ?
                        "Reel could not start LibVLC. Keep the libvlc folder beside Reel.exe." :
                        "Playback failed. Check that the source is readable and try opening it again.");
                }
            }
        }
        finally
        {
            Release();
            if (_vlc != null)
            {
                _vlc.Log -= NativeLog;
                _vlc.Dispose();
                _vlc = null;
            }
            Log("Playback engine closed.");
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetModuleHandleW(string name);

    // VLC 3 src/modules/bank.c writes a cache for every plugin path on reset.
    // Only opt in for our own local runtime with no additional search paths.
    private static bool CanIndexPlugins(string directory, string plugins)
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VLC_PLUGIN_PATH")) ||
            GetModuleHandleW(Path.Combine(directory, "libvlccore.dll")) == 0) return false;
        try
        {
            if (directory.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(directory).DriveType != DriveType.Fixed) return false;
            for (var dir = new DirectoryInfo(plugins); dir != null; dir = dir.Parent)
                if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            return !File.GetAttributes(Path.Combine(directory, "libvlccore.dll")).HasFlag(FileAttributes.ReparsePoint)
                && !Path.Exists(Path.Combine(plugins, "plugins.dat"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private LibVLC Initialize()
    {
        var startup = Stopwatch.StartNew();
        Log("Initializing playback engine.");
        string directory = Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64");
        Core.Initialize(directory);
        string plugins = Path.Combine(directory, "plugins");
        bool index = CanIndexPlugins(directory, plugins);
        // DirectSound uses the stream's own sound buffer for gain and mute.
        // In particular, do not move a Windows device or session volume slider.
        string[] options = ["--ignore-config", "--no-video-title-show", "--no-osd",
            "--no-interact", "--no-metadata-network-access", "--no-auto-preparse",
            "--stats", "--aout=directsound", "--no-volume-save"];
        if (index)
        {
            Log("Indexing the local playback plugins.");
            options = [.. options, "--reset-plugins-cache"];
        }
        var vlc = new LibVLC(options);
        vlc.Log += NativeLog;
        Log($"LibVLC {vlc.Version}, x64, hardware decoding requested. Ready in {startup.ElapsedMilliseconds} ms.");
        return vlc;
    }

    private void Start(string source, string[] options, string? freshRoot, int startSeconds)
    {
        Publish(Blank("Opening"));
        int separator = source.IndexOf("://", StringComparison.Ordinal);
        _kind = separator < 0 ? "file" : source[..separator].ToLowerInvariant();
        if (separator >= 0 && _kind is not ("dvd" or "dvdnav" or "dvdsimple" or "bluray" or "cdda"))
        {
            Finish("Error", "Open a local media file, an optical disc or a disc folder.");
            return;
        }
        if (separator < 0 && !File.Exists(source))
        {
            Finish("Error", "The file is missing or inaccessible. Check the drive and file location.");
            return;
        }

        _vlc ??= Initialize();
        // Native plugin discovery on a cold machine can outlast the user's
        // initial Open command. Do not start a superseded file or touch a disc.
        if (_generation != Volatile.Read(ref _requested)) return;
        var signals = _signals = new Signals(_generation, _kind == "bluray");
        _pauseRequested = _pausePending = false;
        if (freshRoot != null && signals.BluRay)
        {
            _titleChoices = new();
            var input = _discInput = new DiscInput(Log);
            bool Cancelled() => _generation != Volatile.Read(ref _requested);
            if (!input.Load(freshRoot, Cancelled, DatabasePath?.Invoke()))
            {
                if (!Cancelled()) Finish("Error",input.Error ?? "Reel could not start the Blu-ray title reader.");
                return;
            }
            if (Cancelled()) return;
            if (startSeconds > 0 && !input.PositionAt(startSeconds * 1000L))
            {
                Finish("Error","Reel could not start at that time in this title.");
                return;
            }
            PlayTitle(input, signals);
            return;
        }
        _media = new Media(_vlc, separator < 0 ? Path.GetFullPath(source) : source,
            separator < 0 ? FromType.FromPath : FromType.FromLocation);
        foreach (var option in options) _media.AddOption(option);
        PlayMedia(signals);
    }

    private void PlayTitle(DiscInput input, Signals signals)
    {
        signals.UsesAacs = input.Protection.Detected;
        signals.Hint = input.ReaderHint;
        Publish(Blank("Opening") with { UsesAacs=signals.UsesAacs, StartupHint=signals.Hint,
            ReaderErrorCode=input.ReaderHint == null ? null : input.Protection.Code, Title=input.Index, Titles=input.Titles,
            Chapters=input.Chapters, Time=input.Offset, Length=input.Duration });
        _media = new Media(_vlc!,input);
        _media.AddOption(":demux=ts");
        PlayMedia(signals);
        if (_player is not {} p || _titleChoices is not {} choices ||
            _generation != Volatile.Read(ref _requested)) return;
        if (choices.Rate is float rate && p.SetRate(rate) != 0)
            Log("The current input rejected the playback speed.");
        for (int i = 0; i < choices.External.Count; i++)
        {
            bool select = choices.Subtitle == null && i == choices.External.Count - 1;
            if (!p.AddSlave(MediaSlaveType.Subtitle, choices.External[i], select))
                Log("Subtitle file could not be reloaded.");
        }
        choices.RestoreAudio = choices.Audio.HasValue;
        choices.RestoreSubtitle = choices.Subtitle.HasValue;
    }

    private void MoveTitle(long ms, int? title = null)
    {
        var input = _discInput!;
        bool paused = _pauseRequested;
        ReleaseDecoder();
        if (_generation != Volatile.Read(ref _requested)) return;
        if (title.HasValue && title.Value != input.Index) _titleChoices = new();
        if (!(title.HasValue ? input.Select(title.Value) : input.PositionAt(ms)))
        {
            Finish("Error","Reel could not seek to that position in the Blu-ray title.");
            return;
        }
        _pauseRequested = _pausePending = paused;
        var signals = _signals = new Signals(_generation,true);
        PlayTitle(input, signals);
    }

    private void PlayMedia(Signals signals)
    {
        _player = new MediaPlayer(_vlc!);
        _player.Hwnd = _hwnd;
        _player.EnableKeyInput = false;
        _player.EnableMouseInput = false;
        _player.EnableHardwareDecoding = true;
        _player.Volume = _volume;
        _player.Mute = _muted;
        _player.EncounteredError += (_, _) => signals.Failed = true;
        _player.ESAdded += (_, _) => Interlocked.Exchange(ref signals.Refresh, 1);
        _player.ESDeleted += (_, _) => Interlocked.Exchange(ref signals.Refresh, 1);
        if (_generation != Volatile.Read(ref _requested)) return;
        Log($"Open {_kind}.");
        if (!_player.Play(_media!)) Finish("Error", Failure(signals));
    }

    private void NativeLog(object? sender, LogEventArgs e)
    {
        var signals = _signals;
        if (signals == null) return;
        // Never forward unfiltered native logs, which can include paths, file
        // metadata or URLs. Avoid calling the logger or LibVLC on this thread.
        string text = e.Message;
        if (e.Module == "avcodec" && text.Contains("for hardware decoding", StringComparison.OrdinalIgnoreCase))
            signals.Decoder = text;
        else if (signals.BluRay && e.Module == "libbluray" &&
                 text.StartsWith("Disc is using AACS", StringComparison.OrdinalIgnoreCase))
            signals.UsesAacs = true;
        else if (e.Level == LogLevel.Error)
        {
            if (signals.BluRay && BluRayDiagnostic(text) is string reason)
                signals.Hint = reason;
            else if (text.Contains("access denied", StringComparison.OrdinalIgnoreCase))
                signals.Hint ??= "Reel was denied access. Check permissions and whether another player is using the drive.";
            else if (text.Contains("no suitable decoder", StringComparison.OrdinalIgnoreCase))
                signals.Hint ??= "Reel found no suitable decoder for this media format.";
        }
    }

    // VLC 3 modules/access/bluray.c emits these as log errors with --no-interact.
    // AACS detection and metadata warnings alone do not indicate failure.
    internal static string? BluRayDiagnostic(string text)
    {
        bool Has(string value) => text.Contains(value, StringComparison.OrdinalIgnoreCase);
        if (Has("needs a library for AACS decoding"))
            return "Reel couldn't load the AACS library. Keep the complete Reel folder together.";
        if (Has("Missing AACS configuration") || Has("in AACS config file"))
            return "Reel couldn't open this protected title. The AACS reader's configuration is missing or incomplete.";
        if (Has("AACS Host certificate revoked"))
            return "Reel couldn't authenticate this title. The AACS reader reported a revoked certificate.";
        if (Has("AACS MMC failed"))
            return "Reel couldn't complete AACS communication with the Blu-ray drive.";
        if (Has("This disc seems to be encrypted") || Has("Unable decrypt unit"))
            return "Reel received encrypted Blu-ray data that the current reader couldn't decode.";
        if (Has("library for BD+ decoding") || Has("BD+ decoding library does not work"))
            return "Reel couldn't open this title because its BD+ reader is missing or unavailable.";
        if (Has("Blu-ray Disc is corrupted"))
            return "Reel couldn't read the Blu-ray protection metadata.";
        if (Has("Could not set the title") || Has("cannot select bd title") || Has("cannot play bd title"))
            return "Reel found the Blu-ray but couldn't start the selected title.";
        if (Has("bluray: read error") || Has("read from lba") || Has("seek to lba"))
            return "Reel couldn't read the Blu-ray stream. Check the drive and playback configuration.";
        return null;
    }

    private string Failure(Signals signals) => signals.Hint ?? _kind switch
    {
        "bluray" when signals.UsesAacs && _current.DecodedAudio == 0 && _current.DecodedVideo == 0 =>
            "Reel found an AACS-protected title but received no playable stream. Check the drive and playback configuration.",
        "bluray" => "Reel couldn't read a playable Blu-ray stream. Check the drive and selected title.",
        "dvd" or "dvdnav" or "dvdsimple" => "Cannot read this DVD. Check the disc and drive. Reel does not include licensed CSS playback.",
        "cdda" => "Cannot read the audio CD. Check the track and drive.",
        _ => "No playable video or audio found. The file may be damaged, protected or unsupported."
    };

    private void Poll()
    {
        var p = _player!;
        var signals = _signals!;
        if (_discInput?.Error is string failure) { Finish("Error",failure); return; }
        var state = p.State;
        var stats = _media!.Statistics;
        if (_discInput?.ReaderHint is string hint && signals.Hint == hint &&
            (stats.DisplayedPictures > 0 || (stats.DecodedVideo == 0 && stats.DecodedAudio > 1 && p.Time > 0)))
            signals.Hint = null;
        var next = _current with
        {
            Status = state == VLCState.NothingSpecial ? "Opening" : state.ToString(),
            InputBytes = Math.Max(_current.InputBytes, Math.Max(stats.ReadBytes, stats.DemuxReadBytes)),
            StartupHint = stats.DisplayedPictures > 0 || _current.DisplayedPictures > 0 ? null : signals.Hint,
            UsesAacs = signals.UsesAacs,
            DecodedAudio = Math.Max(stats.DecodedAudio, _current.DecodedAudio),
            DecodedVideo = Math.Max(stats.DecodedVideo, _current.DecodedVideo),
            DisplayedPictures = Math.Max(stats.DisplayedPictures, _current.DisplayedPictures),
            Decoder = signals.Decoder
        };
        if (signals.BluRay)
        {
            if (next.UsesAacs && !_current.UsesAacs) Log("Blu-ray reports AACS protection.");
            if (next.InputBytes > 0 && _current.InputBytes == 0) Log("First Blu-ray stream data.");
            if (next.DecodedAudio > 0 && _current.DecodedAudio == 0) Log("First decoded Blu-ray audio.");
            if (next.DecodedVideo > 0 && _current.DecodedVideo == 0) Log("First decoded Blu-ray video.");
            if (next.DisplayedPictures > 0 && _current.DisplayedPictures == 0) Log("First Blu-ray picture displayed.");
        }
        if (signals.Failed || state is VLCState.Error or VLCState.Ended or VLCState.Stopped)
        {
            _current = next;
            // A stream header alone can increment both decoder counters by
            // one without presenting a frame. Preserve working audio-only titles.
            if (signals.BluRay && next.DisplayedPictures == 0 && (next.HasVideo || next.DecodedVideo > 0) &&
                next.DecodedAudio <= 1)
                Finish("Error", signals.Hint ?? "Reel opened the Blu-ray title but received no playable video before it ended.");
            else if (signals.Failed || state == VLCState.Error ||
                (next.DecodedAudio == 0 && next.DecodedVideo == 0 && next.DisplayedPictures == 0))
                Finish("Error", Failure(signals));
            else
                Finish(next.Status);
            return;
        }

        ApplyPause(p);
        if (state is VLCState.Playing or VLCState.Paused or VLCState.Buffering)
        {
            int title = _discInput?.Index ?? p.Title;
#if REEL_QA
            uint w=0,h=0;
            if(p.VoutCount>0 && p.Size(0, ref w, ref h) && w>0 && (pictureWidth!=w || pictureHeight!=h)){
                pictureWidth=w;pictureHeight=h;Log($"Video dimensions {w}x{h}.");
            }
#endif
            next = next with
            {
                Time = Math.Max(0, p.Time),
                Length = Math.Max(0, p.Length),
                Pausable = p.CanPause,
                Seekable = p.IsSeekable,
                Audio = p.AudioTrack,
                Subtitle = p.Spu,
                Title = title,
                Chapter = p.Chapter,
                Rate = p.Rate,
                HasVideo = p.VoutCount > 0 || p.VideoTrack >= 0
            };
            bool refresh = Interlocked.Exchange(ref signals.Refresh, 0) != 0 || title != _current.Title;
            if (refresh || p.AudioTrackCount > next.AudioTracks.Count || p.SpuCount > next.SubtitleTracks.Count)
            {
                next = next with
                {
                    AudioTracks = Choices(p.AudioTrackDescription, "Audio"),
                    SubtitleTracks = Choices(p.SpuDescription, "Subtitle")
                };
                // Track selection is asynchronous. Wait for the matching native
                // ID (including Off, -1) rather than picking a track by order.
                if (_titleChoices is {} choices)
                {
                    if (choices.RestoreAudio && choices.Audio is int audio &&
                        next.AudioTracks.Any(t => t.Id == audio))
                        choices.RestoreAudio = !p.SetAudioTrack(audio);
                    if (choices.RestoreSubtitle && choices.Subtitle is int subtitle &&
                        next.SubtitleTracks.Any(t => t.Id == subtitle))
                        choices.RestoreSubtitle = !p.SetSpu(subtitle);
                }
            }
            if (_discInput == null && (refresh || p.TitleCount > next.Titles.Count))
                next = next with { Titles = p.TitleCount > 0 ? TitleReader.Read(p) : [] };
            if (_discInput == null && (refresh || p.ChapterCount > next.Chapters.Count))
            {
                next = next with
                {
                    Chapters = p.ChapterCount <= 0 ? [] : p.FullChapterDescriptions(-1).Select((chapter, i) =>
                        new Choice(i, string.IsNullOrWhiteSpace(chapter.Name) ? $"Chapter {i + 1}" : chapter.Name.Trim(),
                            chapter.Duration, Offset: chapter.TimeOffset)).ToArray()
                };
            }
            if (refresh) Log($"Tracks: audio {next.AudioTracks.Count(x => x.Id >= 0)}, " +
                $"subtitles {next.SubtitleTracks.Count(x => x.Id >= 0)}, titles {next.Titles.Count}, chapters {next.Chapters.Count}.");
        }
        if (_discInput is {} input)
        {
            long at = input.Offset + Math.Max(0, p.Time);
            next = next with { Time=at, Length=input.Duration, Seekable=input.Duration>0,
                Titles=input.Titles, Title=input.Index, Chapters=input.Chapters,
                Chapter=Array.FindLastIndex(input.Chapters, c=>c.Offset<=at) };
        }
        if (next.Status != _current.Status) Log($"{next.Status} at {next.Time} ms.");
        if (next.Decoder != _current.Decoder && next.Decoder != null) Log(next.Decoder);
        Publish(next);
    }

    private static Choice[] Choices(TrackDescription[] tracks, string type) =>
        tracks.Select((track, i) => new Choice(track.Id, track.Id == -1 ? "Off" :
            string.IsNullOrWhiteSpace(track.Name) ? $"{type} {i + 1}" : track.Name)).ToArray();

    private PlaybackState Blank(string status) => new() { Status = status, Muted = _muted, Volume = _volume };

    private void Publish(PlaybackState state)
    {
        _current = state;
        lock (_gate)
        {
            if (_generation == _requested) _snapshot = state;
        }
    }

    private void Finish(string status, string? error = null)
    {
        var terminal = _current with
        {
            Status = status, Error = error, Seekable = false, Pausable = false, HasVideo = false,
            Time = status == "Ended" && _current.Length > 0 ? _current.Length : _current.Time
        };
        // Disc reads can hold libvlc_media_player_stop for seconds. Show a
        // known failure immediately. Ended still guarantees handle release.
        if (error != null) Publish(terminal);
        Release();
        Log(error ?? status);
        if (error == null) Publish(terminal);
    }

    private void Release()
    {
        _titleChoices = null;
        try { ReleaseDecoder(); }
        finally
        {
            try { _discInput?.Dispose(); }
            finally { _discInput=null; Interlocked.Exchange(ref _drive,null)?.Done.TrySetResult(); }
        }
    }

    private void ReleaseDecoder()
    {
        _discInput?.Interrupt();
        var p = _player;
        var m = _media;
        _signals = null;
        _player = null;
        _media = null;
        var watch = Stopwatch.StartNew();
        try { p?.Stop(); }
        finally
        {
            try { p?.Dispose(); }
            finally
            {
                m?.Dispose();
            }
        }
        if (p != null)
            Log($"Released {_kind} in {watch.ElapsedMilliseconds} ms. Decoded {_current.DecodedVideo} video, " +
                $"{_current.DecodedAudio} audio, displayed {_current.DisplayedPictures} pictures.");
    }

    private void Log(string message)
    {
        try { _log(message); }
        catch (Exception) { /* A disconnected diagnostic sink must not stop playback. */ }
    }

    public Task CloseAsync()
    {
        lock (_gate)
        {
            if (!_queue.IsAddingCompleted)
            {
                ++_requested;
                _queue.CompleteAdding();
            }
        }
        return _worker;
    }

    public void Dispose() => CloseAsync().GetAwaiter().GetResult();
}
