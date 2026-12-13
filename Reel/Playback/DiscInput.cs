using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using Reel.Optical;

namespace Reel.Playback;

// Keep the reader and its drive session open for the entire title. VLC
// consumes the selected playlist. Seeks use the disc time map, not an
// estimate based on average bitrate. Never open an individual clip as media.
internal sealed class DiscInput : MediaInput
{
    internal const string Library = "Reel.TitleReader.dll";
    private const string Digest = "3EDA78AE7207E879FF6957B26514402DBE16445B9E09EAF3863570DA8A5D83ED";
    private const DllImportSearchPath Local = DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32;
    // libbluray 1.5 _validate_unit gives up after the eleventh broken unit.
    private const int Limit = 11;
    private nint disc;
    private IDisposable? registration;
    private readonly Reporter report;
    private readonly Action<string> log;
    private int failures;
    private int count;
    private ulong origin;
    private bool firstRead;
    private volatile bool stopping;
    internal volatile string? Error;
    internal NativeTitles.AacsStatus Protection { get; private set; }
    internal string? ReaderHint { get; private set; }
    internal Choice[] Titles { get; private set; } = [];
    internal Choice[] Chapters { get; private set; } = [];
    internal int Index { get; private set; }
    internal long Offset { get; private set; }
    internal long Duration => Titles[Index].Duration;

    internal static bool Available()
    {
        string path = Path.Combine(AppContext.BaseDirectory, Library);
        return File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) &&
            Discs.TrustedModule(Library, Digest) && (Discs.TrustedOpticalRuntime() || Discs.HasPlaybackServer()) &&
            Environment.GetEnvironmentVariable("BD_DEBUG_FILE") == null &&
            Environment.GetEnvironmentVariable("BD_DEBUG_MASK") == null;
    }

    internal DiscInput(Action<string> logger)
    {
        log = logger;
        // VLC 3 imem-access.c also uses the seek callback to advertise
        // CAN_CONTROL_PACE and CAN_PAUSE. Without it a fast optical drive
        // feeds the decoder as a live stream, dropping reference frames.
        CanSeek = true;
        report = text =>
        {
            if (Marshal.PtrToStringUTF8(text)?.Contains("Unable decrypt unit (AACS)!", StringComparison.Ordinal) == true)
                Interlocked.Increment(ref failures);
        };
    }

    internal bool Load(string root, Func<bool> cancelled, string? databasePath=null)
    {
        using var lease = File.OpenRead(Path.Combine(AppContext.BaseDirectory, Library));
        if (!Available()) return false;
        registration = DiscIo.Install(root);
        if (registration == null)
        {
            Error = "Reel could not start the Blu-ray reader. Check that the full release is extracted and the x64 Visual C++ runtime is available.";
            return false;
        }
        bd_set_debug_mask(0x800);
        bd_set_debug_handler(report);
        bool server = Discs.HasPlaybackServer();
        if (server)
        {
            string helper = Path.Combine(AppContext.BaseDirectory, "makemkvcon64.exe");
            Environment.SetEnvironmentVariable("MAKEMKVCON", helper, EnvironmentVariableTarget.Process);
        }
        log(server ? "Opening with the MakeMKV playback server." : "Opening with the standard playback library.");
        string? config=!server && databasePath!=null && Discs.TrustedOpticalRuntime() ? databasePath : null;
        disc = bd_open(root, config);
        log(disc != 0 ? "Blu-ray reader opened." : "Blu-ray reader open failed.");
        if (cancelled()) return false;
        if (disc != 0)
        {
            Protection = NativeTitles.Protection(disc);
            ReaderHint = Protection.Hint(server);
            if (ReaderHint != null) log($"AACS initialization unavailable (code {Protection.Code}). Checking for playable output.");
            count = checked((int)bd_get_titles(disc, 3, 60));
            if (count == 0) count = checked((int)bd_get_titles(disc, 3, 0));
            log($"Blu-ray titles found: {count}.");
            if (!cancelled() && Select(bd_get_main_title(disc))) return true;
        }
        Error = ReaderHint ?? (server ? "Reel could not open this Blu-ray. Check the MakeMKV evaluation or license and drive availability."
                       : "Reel could not open the main Blu-ray title with the current reader.");
        return false;
    }

    internal bool Select(int index)
    {
        if (index < 0 || index >= count || bd_select_title(disc, (uint)index) != 1) return false;
        (Titles, Chapters) = NativeTitles.Describe(disc, count, index);
        Index = index;
        Offset = 0;
        stopping = false;
        Error = null;
        return true;
    }

    internal bool PositionAt(long ms)
    {
        if (ms < 0 || (Duration > 0 && ms >= Duration) || bd_seek_time(disc, checked((ulong)ms * 90)) < 0) return false;
        Offset = (long)(bd_tell_time(disc) / 90);
        stopping = false;
        Error = null;
        return true;
    }

    internal void Interrupt() => stopping = true;
    public override bool Open(out ulong size)
    {
        size = ulong.MaxValue;
        if (disc == 0 || stopping) return false;
        // A new VLC input may begin partway through the title after a time seek.
        origin = bd_tell(disc);
        firstRead = true;
        return true;
    }

    public override bool Seek(ulong offset)
    {
        if (disc == 0 || stopping || offset > ulong.MaxValue - origin) return false;
        ulong target = origin + offset;
        if (target >= bd_get_title_size(disc)) return false;
        if (target == bd_tell(disc)) return true;
        nint scratch = 0;
        try
        {
            // bd_seek rounds to a random access point. Start strictly before
            // the target so libbluray can rewind to its PAT/PMT on first read.
            long start = bd_seek(disc, target == 0 ? 0 : target - 1);
            if (start < 0 || (ulong)start > target) return false;
            firstRead = false;
            ulong at = (ulong)start;
            const int chunk = 64 * 1024;
            if (at < target) scratch = Marshal.AllocHGlobal(chunk);
            while (at < target && !stopping)
            {
                if (Read(scratch, (uint)Math.Min(target - at, chunk)) <= 0) return false;
                ulong next = bd_tell(disc);
                if (next > target) return false;
                at = next;
            }
            return !stopping && at == target;
        }
        catch (Exception) { Error = "Reel could not seek in the Blu-ray stream."; return false; }
        finally { if (scratch != 0) Marshal.FreeHGlobal(scratch); }
    }
    public override void Close() { }

    public override int Read(nint buffer, uint size)
    {
        if (disc == 0 || stopping || size == 0) return 0;
        // A short native callback can occur at a clip boundary. Do not mix
        // a generic Win32 error with an explicit protection failure.
        try
        {
            for (int attempt = 0; attempt < Limit && !stopping; attempt++)
            {
                int before = Volatile.Read(ref failures);
                int n = bd_read(disc, buffer, (int)Math.Min(size, 128u * 1024));
                if (stopping) return 0;
                if (firstRead && n > 0)
                {
                    // _bd_read can include the preceding transport headers.
                    ulong end = bd_tell(disc);
                    if (end >= (ulong)n) origin = end - (ulong)n;
                    firstRead = false;
                }
                if (DiscIo.Failures != 0)
                {
                    Error = $"Reel could not read this part of the Blu-ray (Windows error {DiscIo.LastError}).";
                    return -1;
                }
                if (before == Volatile.Read(ref failures))
                {
                    if (n < 0) Error = "Reel could not read this part of the Blu-ray.";
                    return n;
                }
                // libbluray 1.5 _bd_read returns the already validated prefix
                // when the next block fails. Its offset need not be packet-aligned.
                if (n > 0) return n;
                if (n < 0) break;
            }
            if (!stopping) Error = "Reel opened the title, but the AACS reader could not decrypt the video blocks.";
        }
        catch (Exception) { Error = "Reel lost access to the Blu-ray reader."; }
        return -1;
    }

    protected override void Dispose(bool disposing)
    {
        if (registration != null)
        {
            if (disc != 0) bd_close(disc);
            disc = 0;
            bd_set_debug_handler(null);
            GC.KeepAlive(report);
            registration.Dispose();
            registration = null;
            log($"Title reader closed. Fresh reads={DiscIo.Reads}, errors={DiscIo.Failures}, AACS failures={failures}, handles={DiscIo.Opened-DiscIo.Closed}.");
        }
        base.Dispose(disposing);
    }

    private delegate void Reporter(nint message);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern void bd_set_debug_handler(Reporter? report);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern void bd_set_debug_mask(uint mask);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern nint bd_open(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string root, [MarshalAs(UnmanagedType.LPUTF8Str)] string? settings);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern void bd_close(nint disc);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern uint bd_get_titles(nint disc, byte flags, uint minimum);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern int bd_get_main_title(nint disc);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern int bd_select_title(nint disc, uint title);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern int bd_read(nint disc, nint buffer, int bytes);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern long bd_seek_time(nint disc, ulong ticks);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern ulong bd_tell(nint disc);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern long bd_seek(nint disc, ulong offset);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern ulong bd_get_title_size(nint disc);
    [DllImport(Library), DefaultDllImportSearchPaths(Local)] private static extern ulong bd_tell_time(nint disc);
}
