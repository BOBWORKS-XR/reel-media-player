using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Reel.Optical;

public enum DiscKind { Dvd, BluRay, AudioCd, Unknown }
public enum ProbeStep { Drive, Volume, Index, Reader, Dvd, Cd, Release }

public sealed record DiscSource(string Root, DiscKind Kind, string Label, string Mrl,
    string[] Options, bool IsPhysical, string? Warning)
{
    // A directory name alone cannot establish encryption.
    public bool HasProtectionIndicators { get; init; }
    public int AudioTrackCount { get; init; }

    public DiscSource ForAudioTrack(int number)
    {
        if (Kind != DiscKind.AudioCd || number < 1 || number > AudioTrackCount)
            throw new ArgumentOutOfRangeException(nameof(number));
        return this with { Options = [FormattableString.Invariant($":cdda-track={number}")] };
    }
}

public static class Discs
{
    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
    private const int Arrival = 0x8000, RemovalComplete = 0x8004, Volume = 2, Media = 1;
    private const uint FailCriticalErrors = 1;

    // DriveType only. VolumeLabel, IsReady and all directory operations are for explicit opens.
    public static string[] Drives() => DriveInfo.GetDrives()
        .Where(d => d.DriveType == DriveType.CDRom).Select(d => d.Name).ToArray();

    // Call synchronously from WM_DEVICECHANGE. The message's pointer expires on return.
    // The mask can cover multiple letters. The caller matches against the active drive.
    public static bool IsMediaChange(nint wParam, nint lParam, out string[] roots, out bool removed)
    {
        roots = [];
        removed = false;
        if ((wParam != Arrival && wParam != RemovalComplete) || lParam == 0)
            return false;
        // DEV_BROADCAST_VOLUME contains four DWORDs followed by a WORD (dbt.h).
        if (Marshal.ReadInt32(lParam) < 18 || Marshal.ReadInt32(lParam, 4) != Volume ||
            (Marshal.ReadInt16(lParam, 16) & Media) == 0)
            return false;

        int mask = Marshal.ReadInt32(lParam, 12);
        roots = Enumerable.Range(0, 26).Where(i => (mask & (1 << i)) != 0)
            .Select(i => $"{(char)('A' + i)}:\\").ToArray();
        removed = roots.Length > 0 && wParam == RemovalComplete;
        return roots.Length > 0;
    }

    // Intended for explicit Open Folder and drop actions only, on a worker thread.
    public static bool LooksLikeDiscFolder(string path)
    {
        var (root, hint) = Normalize(path);
        return hint != DiscKind.Unknown || IsOpticalRoot(root) ||
               HasBluRayIndex(root) || HasDvdIndex(root);
    }

    // Never call from the drive list or a device notification. No autoplay, eject,
    // exclusive volume handles, retained directory enumerators or polling.
    public static DiscSource Probe(string path, Action<ProbeStep>? step = null)
    {
        var (root, hint) = Normalize(path);
        bool physical = IsOpticalRoot(root);
        // Suppress only the current thread's empty-drive error box during the probe.
        bool changed = SetThreadErrorMode(GetThreadErrorMode() | FailCriticalErrors, out uint prior);
        try
        {
            return Inspect(root, hint, physical, step);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException($"Windows denied access to {root}. Check the drive or folder permissions.", ex);
        }
        catch (IOException ex) when (ex is not ProtectedDvdException && physical &&
                                       (ex.HResult & 0xFFFF) is 2 or 3 or 21 or 32 or 1112 or 1167)
        {
            throw new IOException($"{root[..2]} is empty, disconnected or busy. Insert a disc and choose Open Disc again.", ex);
        }
        finally
        {
            if (changed) SetThreadErrorMode(prior, out _);
        }
    }

    private static DiscSource Inspect(string root, DiscKind hint, bool physical, Action<ProbeStep>? step)
    {
        string label = Path.GetFileName(root);
        if (physical)
        {
            step?.Invoke(ProbeStep.Drive);
            var drive = new DriveInfo(root);
            if (!drive.IsReady)
                throw new IOException($"{root[..2]} is not ready. Insert a disc and choose Open Disc again.");
            step?.Invoke(ProbeStep.Volume);
            try { label = drive.VolumeLabel.Trim(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A missing label does not determine whether the disc can be read.
            }
        }
        if (string.IsNullOrWhiteSpace(label)) label = root;

        // DriveInfo.IsReady already checked the physical root. Resolve each
        // index only once per insertion request. Never cache across requests.
        step?.Invoke(ProbeStep.Index);
        if (!physical && !Directory.Exists(root))
            throw new DirectoryNotFoundException($"Cannot read {root}. Check that the folder or drive is available.");

        bool bluRay = hint != DiscKind.Dvd && HasBluRayIndex(root);
        if (hint == DiscKind.BluRay || bluRay)
        {
            if (!bluRay)
                throw new InvalidDataException("Missing BDMV index. Choose the root of a complete Blu-ray folder.");
            step?.Invoke(ProbeStep.Reader);
            // Always address the complete title structure. Never retry individual streams.
            bool marked = ProtectionIndicator(root) != null;
            if (marked && ExternalProviderPresent())
                return new DiscSource(root, DiscKind.BluRay, label, "", [], physical,
                    "Reel detected a conflicting or changed Blu-ray component. Use the complete Reel folder.")
                    { HasProtectionIndicators = true };
            return new DiscSource(root, DiscKind.BluRay, label, Mrl("bluray", root),
                [":no-bluray-menu"], physical, null) { HasProtectionIndicators = marked };
        }

        bool dvd = HasDvdIndex(root);
        if (hint == DiscKind.Dvd || dvd)
        {
            if (!dvd)
                throw new InvalidDataException("Missing VIDEO_TS.IFO. Choose the root of a complete DVD-Video folder.");
            step?.Invoke(ProbeStep.Dvd);
            if (physical) DvdCopyright.RequireClear(root, label);
            return new DiscSource(root, DiscKind.Dvd, label, Mrl("dvdsimple", root), [], physical, null);
        }

        if (physical)
        {
            step?.Invoke(ProbeStep.Cd);
            int tracks = Directory.EnumerateFiles(root, "*.cda", SearchOption.TopDirectoryOnly).Count();
            if (tracks > 0)
                return new DiscSource(root, DiscKind.AudioCd, label, Mrl("cdda", root),
                    [":cdda-track=1"], true, null) { AudioTrackCount = tracks };
        }
        throw new InvalidDataException("No DVD-Video, Blu-ray or audio CD found. For a data disc, choose Open File.");
    }

    internal static bool TrustedOpticalRuntime() =>
        File.Exists(Path.Combine(AppContext.BaseDirectory, "libaacs.dll")) && !ExternalProviderPresent();

    // libbluray 1.4.1 disc/{aacs,bdplus}.c and file/dl_win32.c. Check the
    // normal x64 override and DLL search locations before opening marked media.
    private static bool ExternalProviderPresent()
    {
        foreach (string key in new[] { "LIBAACS_PATH", "LIBBDPLUS_PATH", "VLC_PLUGIN_PATH" })
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key))) return true;
        // The local provider is the original x64 MSYS2 package. libbluray
        // loads it on demand. No application code reads the user profile.
        if (File.Exists(Path.Combine(Environment.SystemDirectory,"libaacs.dll"))) return true;
        if (File.Exists(Path.Combine(AppContext.BaseDirectory,"libaacs.dll")))
        {
            if (!TrustedModule("libaacs.dll", "E9784832608C571C39139483EA23C27C4B109B8A9510C498D27C1DF8009EBC73") ||
                !TrustedModule("libgcrypt-20.dll", "8E4CDC7B156E8D62A2D53D6B21BC23CEB006C43EBB87526C646A6AC555E314A0") ||
                !TrustedModule("libgpg-error-0.dll", "B55D272C7CA8FB63B6084916C0A28DB2EAD08F6950805E9C0648B6F51C3D2CAB"))
                return true;
        }
        else if (GetModuleHandleW("libaacs.dll") != 0) return true;
        foreach (string name in new[] { "libbdplus.dll", "libmmbd.dll", "libmmbd64.dll" })
            if (GetModuleHandleW(name) != 0 || File.Exists(Path.Combine(AppContext.BaseDirectory, name)) ||
                File.Exists(Path.Combine(Environment.SystemDirectory, name))) return true;
        return false;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetModuleHandleW(string name);

    private static bool TrustedModule(string name,string sha)
    {
        string path=Path.Combine(AppContext.BaseDirectory,name);
        if (!File.Exists(path)) return false;
        var module=GetModuleHandleW(name);
        if (module != 0)
        {
            var loaded = new StringBuilder(32768);
            if (GetModuleFileNameW(module,loaded,loaded.Capacity)==0 || !loaded.ToString().Equals(path,IgnoreCase))
                return false;
        }
        using var file=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file))==sha;
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int GetModuleFileNameW(nint module,StringBuilder path,int count);

    private static string? ProtectionIndicator(string root)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(root))
        {
            string name = Path.GetFileName(entry);
            if (name.Equals("AACS", IgnoreCase) || name.Equals("AACS2", IgnoreCase))
                return name.ToUpperInvariant();
            if (name.Equals("BDSVM", IgnoreCase)) return "BD+";
        }
        return null;
    }

    private static bool HasBluRayIndex(string root) =>
        File.Exists(Path.Combine(root, "BDMV", "index.bdmv")) ||
        File.Exists(Path.Combine(root, "BDMV", "BACKUP", "index.bdmv")) ||
        File.Exists(Path.Combine(root, "BDMV", "INDEX.BDM"));

    private static bool HasDvdIndex(string root) =>
        File.Exists(Path.Combine(root, "VIDEO_TS", "VIDEO_TS.IFO")) ||
        File.Exists(Path.Combine(root, "VIDEO_TS", "VIDEO_TS.BUP"));

    private static bool IsOpticalRoot(string path) =>
        path.Length == 3 && path[1] == ':' && path[2] == '\\' &&
        new DriveInfo(path).DriveType == DriveType.CDRom;

    private static (string Root, DiscKind Hint) Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.Length == 2 && char.IsAsciiLetter(path[0]) && path[1] == ':') path += "\\";
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string leaf = Path.GetFileName(root);
        if (leaf.Equals("index.bdmv", IgnoreCase) || leaf.Equals("index.bdm", IgnoreCase) ||
            leaf.Equals("MovieObject.bdmv", IgnoreCase) || leaf.Equals("VIDEO_TS.IFO", IgnoreCase))
            root = Path.GetDirectoryName(root)!;

        leaf = Path.GetFileName(root);
        if (leaf.Equals("BDMV", IgnoreCase)) return (Path.GetDirectoryName(root)!, DiscKind.BluRay);
        if (leaf.Equals("VIDEO_TS", IgnoreCase)) return (Path.GetDirectoryName(root)!, DiscKind.Dvd);
        return (root, DiscKind.Unknown);
    }

    // Mirrors the Windows drive-letter form of VLC 3's vlc_path2uri. Escape each
    // path component once, preserving literal percent sequences and '#' in names.
    internal static string Mrl(string scheme, string root)
    {
        if (root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            string[] components = root[2..].Split('\\');
            return $"{scheme}://{components[0]}/" +
                string.Join('/', components.Skip(1).Select(Uri.EscapeDataString));
        }
        return $"{scheme}:///{root[..2]}/" +
            string.Join('/', root[3..].Split('\\').Select(Uri.EscapeDataString));
    }

    public static string FailureMessage(DiscSource source, string? detail = null)
    {
        if (source.Warning is not null) return source.Warning;
        if (source.Kind == DiscKind.BluRay && detail?.StartsWith("Reel ", StringComparison.Ordinal) == true)
            return $"{source.Label}  ·  {detail}";
        if (source.Kind == DiscKind.AudioCd)
            return "Cannot read this CD track. Check the disc and try another track.";
        if (!source.IsPhysical)
            return "Cannot play this disc folder. Choose a complete, unprotected DVD or Blu-ray folder with playable titles.";
        return "Cannot read the disc. Check for damage or another app using the drive. Protected discs need a compatible licensed player.";
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetThreadErrorMode();
    [DllImport("kernel32.dll")]
    private static extern bool SetThreadErrorMode(uint mode, out uint oldMode);
}
