using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace Reel;

// This class must run before the first reference to LibVLCSharp or Player.
internal static class DependencyInstaller
{
    private const string Vlc = "libvlc/win-x64/";
    private const string NuGet = "https://api.nuget.org/v3-flatcontainer/";
    private const string Msys = "https://repo.msys2.org/mingw/ucrt64/mingw-w64-ucrt-x86_64-";

    private sealed record Package(string Name, string Url, long Size, string Digest,
        string? Member = null, string? Target = null, string? DllDigest = null);

    // Hash the actual .nupkg transfer bytes, including NuGet repository signatures.
    private static readonly Package[] Packages =
    [
        new("LibVLCSharp", NuGet+"libvlcsharp/3.10.2/libvlcsharp.3.10.2.nupkg", 2778000,
            "A7473E6D7C3595C74D3FB42BB0791053224D07B797ADCEE8C16F00E6F99BB8F9"),
        new("LibVLC", NuGet+"videolan.libvlc.windows.gpl/3.0.24/videolan.libvlc.windows.gpl.3.0.24.nupkg", 193635491,
            "687F83F132D7CBEC3EE41AAC5B1A2C64BEB9873CAA9952B0DECB97ED4B8626F4"),
        new("libaacs", Msys+"libaacs-0.12.0-1-any.pkg.tar.zst", 115691,
            "39E69973ED474E6DE857350773834A8E031DB5D090CA6BD4F96E19DA3C5CC848",
            "ucrt64/bin/libaacs-0.dll", "libaacs.dll",
            "E9784832608C571C39139483EA23C27C4B109B8A9510C498D27C1DF8009EBC73"),
        new("libgcrypt", Msys+"libgcrypt-1.12.5-1-any.pkg.tar.zst", 1593611,
            "43833CD3F842660D4889404953AAB0795C8AE364BE8D648AC31E11C06238DECC",
            "ucrt64/bin/libgcrypt-20.dll", "libgcrypt-20.dll",
            "8E4CDC7B156E8D62A2D53D6B21BC23CEB006C43EBB87526C646A6AC555E314A0"),
        new("libgpg-error", Msys+"libgpg-error-1.62-1-any.pkg.tar.zst", 446256,
            "7709E98149F27E76FB073B7E10CA786AD51E4D4AB393BA19B23C18CDA1A86D06",
            "ucrt64/bin/libgpg-error-0.dll", "libgpg-error-0.dll",
            "B55D272C7CA8FB63B6084916C0A28DB2EAD08F6950805E9C0648B6F51C3D2CAB")
    ];

    private static readonly string[] Required =
    [
        "LibVLCSharp.dll",
        Vlc+"libvlc.dll", Vlc+"libvlccore.dll", Vlc+"plugins/codec/libavcodec_plugin.dll",
        Vlc+"plugins/access/liblibbluray_plugin.dll", Vlc+"plugins/access/libdvdread_plugin.dll",
        Vlc+"plugins/demux/libts_plugin.dll", // Blu-ray chains the MPEG-TS demuxer after opening the title.
        Vlc+"plugins/demux/libmkv_plugin.dll", Vlc+"plugins/demux/libmp4_plugin.dll"
    ];

    private static readonly string[] StockOptical = ["libaacs.dll", "libgcrypt-20.dll", "libgpg-error-0.dll"];

    internal static bool Ready(string root)
    {
        bool Present(string name) => File.Exists(Path.Combine(root, name));
        if (!Required.All(Present)) return false;
        if (StockOptical.All(Present)) return true;
        // The installer must still validate its own staging directory independently.
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).Equals(
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase) &&
            Optical.Discs.HasPlaybackServer();
    }

    internal static Task InstallAsync(string root, IProgress<string> progress, CancellationToken token) =>
        Task.Run(() => InstallCore(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), progress, token), token);

    private static async Task InstallCore(string root, IProgress<string> progress, CancellationToken token)
    {
        if (Ready(root)) return;
        const string writable = "Extract Reel into a new writable folder and try again.";
        string stage = Path.Combine(root, ".reel-setup-"+Guid.NewGuid().ToString("N"));
        string files = Path.Combine(stage, "files");
        string tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
        if (!File.Exists(tar)) throw new IOException("Windows tar.exe is missing. Use Windows with Zstandard support.");
        try
        {
            CheckPath(root, directory:true);
            Directory.CreateDirectory(files);
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            foreach (var package in Packages)
            {
                token.ThrowIfCancellationRequested();
                string path = Path.Combine(stage, package.Name+".archive");
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read))
                {
                    await Download(client, package, file, progress, token);
                    progress.Report($"Extracting {package.Name}…");
                    if (package.Member is null) await ExtractZip(file, files, token);
                    else await ExtractDll(tar, package, path, files, token);
                }
                File.Delete(path);
            }

            // Compare all conflicts first. Publish only verified files, with no overwrite.
            progress.Report("Checking playback files…");
            string[] staged = Directory.GetFiles(files, "*", SearchOption.AllDirectories);
            if (staged.Length != 465 || !Ready(files))
                throw new InvalidDataException("A verified package is incomplete. Download the latest Reel build.");
            var pending = new List<(string Source, string Target)>();
            foreach (string source in staged)
            {
                token.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(files, source);
                string target = root;
                var parts = relative.Split(Path.DirectorySeparatorChar);
                for (int i = 0; i < parts.Length; i++)
                {
                    target = Path.Combine(target, parts[i]);
                    CheckPath(target, directory:i < parts.Length-1);
                }
                if (!File.Exists(target)) pending.Add((source, target));
                else if (Hash(source) != Hash(target))
                    throw new IOException($"Another version of {relative} already exists. {writable}");
            }
            // Keep the main native library absent until all other files are in place.
            foreach (var (source, target) in pending.OrderBy(p => Path.GetFileName(p.Target) == "libvlc.dll"))
            {
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(source, target, overwrite:false);
            }
        }
        catch (UnauthorizedAccessException ex) { throw new IOException(writable, ex); }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new IOException("Playback setup timed out. Check your connection and try again.", ex);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive:true);
        }
    }

    private static void CheckPath(string path, bool directory)
    {
        if (!Directory.Exists(path) && !File.Exists(path)) return;
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Reel cannot install through a link. Extract the ZIP to a new local folder.");
        if (((attributes & FileAttributes.Directory) != 0) != directory)
            throw new IOException("An existing file or folder blocks setup. Extract the ZIP to a new folder.");
    }

    private static string Hash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    private static async Task Download(HttpClient client, Package package, FileStream file,
        IProgress<string> progress, CancellationToken token)
    {
        progress.Report($"Downloading {package.Name}…");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(15));
        try
        {
            using var response = await client.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            response.EnsureSuccessStatusCode();
            using var input = await response.Content.ReadAsStreamAsync(limit.Token);
            var buffer = new byte[81920];
            long reported = 0;
            int n;
            while ((n = await input.ReadAsync(buffer, limit.Token)) != 0)
            {
                if (file.Position+n > package.Size) throw new InvalidDataException($"{package.Name} exceeds its expected size.");
                await file.WriteAsync(buffer.AsMemory(0,n), limit.Token);
                if (file.Position-reported >= 2_000_000)
                {
                    reported = file.Position;
                    progress.Report($"Downloading {package.Name}… {reported*100/package.Size}%");
                }
            }
        }
        catch (HttpRequestException ex)
        {
            throw new IOException($"Could not download {package.Name} from {new Uri(package.Url).Host}. Check your connection and retry.", ex);
        }
        file.Position = 0;
        var digest = await SHA256.HashDataAsync(file, token);
        if (file.Length != package.Size || Convert.ToHexString(digest) != package.Digest)
            throw new InvalidDataException($"{package.Name} failed verification. Get a fresh copy of Reel and retry.");
        file.Position = 0;
    }

    // Mirror the x64 include list from the pinned VideoLAN NuGet targets.
    private static async Task ExtractZip(Stream input, string files, CancellationToken token)
    {
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen:true);
        const string prefix = "build/x64/";
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = entry.FullName;
            if (name == "lib/net10.0/LibVLCSharp.dll") name = "LibVLCSharp.dll";
            else if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                string relative = name[prefix.Length..];
                if (relative is not ("libvlc.dll" or "libvlc.lib" or "libvlccore.dll" or "libvlccore.lib") &&
                    !relative.StartsWith("plugins/", StringComparison.Ordinal) &&
                    !relative.StartsWith("lua/", StringComparison.Ordinal) &&
                    !relative.StartsWith("hrtfs/", StringComparison.Ordinal)) continue;
                if (relative == "plugins/plugins.dat") continue;
                name = Vlc + relative;
            }
            else continue;
            if (name.Contains(':') || name.Contains('\\') || name.Split('/').Any(s => s is "" or "." or ".."))
                throw new InvalidDataException("Unsafe package entry.");
            string target = Path.Combine(files,name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var output = new FileStream(target,FileMode.CreateNew,FileAccess.Write);
            using var source = entry.Open();
            await source.CopyToAsync(output, token);
        }
    }

    private static async Task ExtractDll(string tar, Package package, string archive, string files, CancellationToken token)
    {
        var start = new ProcessStartInfo(tar)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-xOf", archive, package.Member! }
        };
        start.Environment["PATH"] = Environment.SystemDirectory;
        string path = Path.Combine(files,package.Target!);
        using var process = Process.Start(start) ?? throw new IOException("Unable to start Windows tar.exe.");
        try
        {
            var errors = process.StandardError.ReadToEndAsync(token);
            using (var output = new FileStream(path,FileMode.CreateNew,FileAccess.Write))
                await process.StandardOutput.BaseStream.CopyToAsync(output,token);
            await process.WaitForExitAsync(token);
            string details = await errors;
            if (process.ExitCode != 0)
                throw new IOException($"Cannot unpack {package.Name}. Windows tar.exe needs Zstandard support. {details.Trim()}");
            if (Hash(path) != package.DllDigest) throw new InvalidDataException($"{package.Target} failed SHA-256 verification.");
        }
        finally
        {
            if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(); }
        }
    }
}
