using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Reel.Export;

internal enum StereoLayout { FullSbs, HalfSbs, FullOu, HalfOu }

internal static class StereoExport
{
    // SHA-256 of bdtools.exe inside the official bdtools_0.22.0_windows_amd64.zip.
    private const string Digest="00F93DD49C23CBE890D4549D9923D82900CF449EE235B8BF43DAC89AB556118E";
    private const string Install="Download bdtools_0.22.0_windows_amd64.zip from " +
        "https://github.com/brunoga/bdtools/releases/tag/v0.22.0 and extract bdtools.exe next to Reel.exe.";
    private const string NoStereo="This playlist needs both the H.264 base view and the MVC dependent view. Choose a 3D Blu-ray title.";

    private static FileStream OpenTool()
    {
        var dirs=(Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d=>d.Trim().Trim('"')).Where(Path.IsPathFullyQualified)
            .Where(d=>!Path.TrimEndingDirectorySeparator(Path.GetFullPath(d))
                .Equals(Environment.CurrentDirectory,StringComparison.OrdinalIgnoreCase));
        foreach(string directory in dirs.Prepend(AppContext.BaseDirectory))
        {
            string path=Path.Combine(directory,"bdtools.exe");
            if(!File.Exists(path))continue;
            var file=File.OpenRead(path);
            try
            {
                if(Convert.ToHexString(SHA256.HashData(file))!=Digest)
                    throw new InvalidDataException("This bdtools.exe failed verification. "+Install);
                return file;
            }
            catch { file.Dispose();throw; }
        }
        throw new FileNotFoundException(Install);
    }

    internal static Task RunAsync(ExportSource source,string destination,StereoLayout layout,
        IProgress<TimeSpan> progress,CancellationToken token) => Task.Run(async ()=>
    {
        if(source.BluRayPlaylist is not int number)throw new InvalidDataException(NoStereo);
        MediaExport.ValidateSource(source,stereo:true);
        string mode=layout switch
        {
            StereoLayout.FullSbs=>"full",StereoLayout.HalfSbs=>"half",
            StereoLayout.FullOu=>"ou",StereoLayout.HalfOu=>"half-ou",
            _=>throw new ArgumentOutOfRangeException(nameof(layout))
        };
        string target=MediaExport.DestinationPath(destination);
        if(!Path.GetExtension(target).Equals(".mkv",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a filename ending in .mkv.");
        string folder=Path.GetDirectoryName(target)!;
        if(!Directory.Exists(folder))throw new DirectoryNotFoundException("Choose an existing folder for the exported file.");
        if(Path.Exists(target))throw new IOException("That file already exists. Choose a new name.");

        // Pass exactly this MPLS to both operations. Folder auto-selection could pick a different cut.
        string playlist=Path.Combine(Path.GetFullPath(source.Path),"BDMV","PLAYLIST",number.ToString("D5",CultureInfo.InvariantCulture)+".mpls");
        using var tool=OpenTool();
        using var title=File.OpenRead(playlist);
        await VerifyPairAsync(tool.Name,playlist,token);
        token.ThrowIfCancellationRequested();
        MediaExport.ValidateSource(source,stereo:true);

        // A private work directory keeps partial output and the encoder's resume data
        // together. Publish only by a same-volume, non-replacing rename.
        string stage=Path.Combine(folder,$".reel-3d-{Guid.NewGuid():N}");
        string output=Path.Combine(stage,"stereo.mkv");
        Directory.CreateDirectory(stage);
        try
        {
            var report=new EncodeReport(progress);
            await ExecuteAsync(tool.Name,["--input",playlist,"--output",output,"--temp",stage,
                "--layout",mode,"--encoder","builtin","--codec","h264","--decoder","cpu"],report.Read,token);
            if(!report.BothViews || !report.Encoded || !File.Exists(output) || new FileInfo(output).Length==0)
                throw new InvalidDataException("No complete stereo video was produced. Check the selected 3D title.");
            token.ThrowIfCancellationRequested();
            File.Move(output,target,overwrite:false);
        }
        finally { if(Directory.Exists(stage))Directory.Delete(stage,recursive:true); }
    },token);

    private static async Task VerifyPairAsync(string tool,string playlist,CancellationToken token)
    {
        // bdtools also processes ordinary 2D titles. Reject those before starting any encode.
        string json=await ExecuteAsync(tool,["--list","--json","--input",playlist],null,token);
        try
        {
            using var doc=JsonDocument.Parse(json);
            var ids=doc.RootElement.GetProperty("tracks").EnumerateArray()
                .Select(track=>track.GetProperty("stream_id").GetString()).ToArray();
            if(ids.Count(id=>id=="V_MPEG4/ISO/AVC")!=1 || ids.Count(id=>id=="V_MPEG4/ISO/MVC")!=1)
                throw new InvalidDataException(NoStereo);
        }
        catch(Exception ex) when(ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException("Cannot verify both views of this 3D Blu-ray title.",ex);
        }
    }

    // bdtools 0.22.0 emits progress on stderr as frame counts at the source frame rate.
    private sealed class EncodeReport(IProgress<TimeSpan> progress)
    {
        private double secondsPerFrame;
        internal bool BothViews { get; private set; }
        internal bool Encoded { get; private set; }
        internal void Read(string line)
        {
            if(line.StartsWith("bdtools: source: base view track ",StringComparison.Ordinal) &&
                line.Contains(", dependent view track ",StringComparison.Ordinal))
            {
                BothViews=true;
                progress.Report(TimeSpan.Zero);
            }
            string[] parts=line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(parts is ["bdtools:", "frame", "rate", var rate] && rate.Split('/') is [var num,var den] &&
                int.TryParse(num,out int n) && int.TryParse(den,out int d) && n>0 && d>0)
                secondsPerFrame=(double)d/n;
            string? count=parts switch
            {
                ["bdtools:","encoded",var frames,"frames",..]=>frames,
                ["bdtools:",var frames,"of",_,"frames","encoded",..]=>frames,
                ["bdtools:",var frames,"frames","encoded",..]=>frames,
                _=>null
            };
            if(!int.TryParse(count,out int done) || done<=0)return;
            if(parts[1]=="encoded")Encoded=true;
            if(secondsPerFrame>0)progress.Report(TimeSpan.FromSeconds(done*secondsPerFrame));
        }
    }

    private static async Task<string> ExecuteAsync(string tool,string[] args,Action<string>? report,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var child=new Process{StartInfo=new ProcessStartInfo(tool)
        {
            WorkingDirectory=Path.GetDirectoryName(tool)!,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true
        }};
        // The pinned build processes MVC and encodes H.264 in-process.
        child.StartInfo.Environment["PATH"]=Environment.SystemDirectory;
        foreach(string arg in args)child.StartInfo.ArgumentList.Add(arg);
        try { child.Start(); }
        catch(Win32Exception ex){throw new IOException("Cannot start bdtools.exe. "+Install,ex);}
        // The encoder can be silent for 30 seconds between frame reports. Stop it
        // immediately even if the redirected error pipe is blocked in a read.
        void Stop()
        {
            try { if(!child.HasExited)child.Kill(entireProcessTree:true); }
            catch(InvalidOperationException) when(child.HasExited) { }
            catch(Win32Exception) when(child.HasExited) { }
        }
        using var cancel=token.Register(Stop);
        var stdout=child.StandardOutput.ReadToEndAsync();
        try
        {
            string? last=null;
            while(await child.StandardError.ReadLineAsync(token) is string line)
            {
                if(line.Length!=0)last=line;
                report?.Invoke(line);
            }
            await child.WaitForExitAsync(token);
            string result=await stdout;
            token.ThrowIfCancellationRequested();
            if(child.ExitCode!=0)
                throw new IOException("bdtools could not process this title. "+(last is {Length:<300}?last:"Check the source and available disk space."));
            return result;
        }
        finally
        {
            Stop();
            await child.WaitForExitAsync();
            await stdout;
        }
    }
}
