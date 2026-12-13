using System;
using System.Collections.Generic;

namespace Reel.Playback;

/// <summary>Track IDs are native IDs. For titles/chapters, duration and offset are milliseconds.</summary>
public sealed record Choice(int Id, string Name, long Duration = 0, bool IsMenu = false, long Offset = 0);

/// <summary>An immutable view of one input. No native objects are exposed to the UI.</summary>
public sealed record PlaybackState
{
    public string Status { get; init; } = "Idle";
    public long Time { get; init; }
    public long Length { get; init; }
    public bool Seekable { get; init; }
    public bool Pausable { get; init; }
    public int Volume { get; init; } = 100;
    public bool Muted { get; init; }
    public int Audio { get; init; } = -1;
    public int Subtitle { get; init; } = -1;
    public int Title { get; init; } = -1;
    public int Chapter { get; init; } = -1;
    public float Rate { get; init; } = 1;
    public bool HasVideo { get; init; }
    public string? Error { get; init; }
    // An advisory message is not a terminal failure. A read may recover.
    public string? StartupHint { get; init; }
    internal int? ReaderErrorCode { get; init; }
    public bool UsesAacs { get; init; }
    public long InputBytes { get; init; }
    public IReadOnlyList<Choice> AudioTracks { get; init; } = Array.Empty<Choice>();
    public IReadOnlyList<Choice> SubtitleTracks { get; init; } = Array.Empty<Choice>();
    public IReadOnlyList<Choice> Titles { get; init; } = Array.Empty<Choice>();
    public IReadOnlyList<Choice> Chapters { get; init; } = Array.Empty<Choice>();
    public int DecodedAudio { get; init; }
    public int DecodedVideo { get; init; }
    public int DisplayedPictures { get; init; }
    public string? Decoder { get; init; }
}
