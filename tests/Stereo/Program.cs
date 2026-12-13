using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Reel.Export;

// Test only the unprotected, nine-frame MVC conformance fixture from bdtools v0.22.0.
// The second input is Reel's generated 2D fixture set. Both must be on local fixed disks.
if(args.Length!=2)throw new ArgumentException("Supply the bdtools testdata/bluray/folder path and Reel's generated media folder.");
string fixture=Path.GetFullPath(args[0]), media=Path.GetFullPath(args[1]);
if(new DriveInfo(fixture).DriveType!=DriveType.Fixed || new DriveInfo(media).DriveType!=DriveType.Fixed ||
    File.ReadAllText(Path.Combine(media,"Broken.mp4")).Trim()!="Reel test fixture: deliberately invalid data.")
    throw new ArgumentException("Expected local generated fixtures.");
foreach(var (name,sha) in new[]{
    ("PLAYLIST/00000.mpls","DE9731B528E21B99C7409EF7F5CF5BBC5F69DD8431320A8747C17177AD58A7E2"),
    ("STREAM/00000.m2ts","614918790CDEDB3AEB049BBB6234A180FFBDB12D31D0704F5DC773E7CAF77BD4"),
    ("STREAM/00001.m2ts","7B78B84CF3BBBCD5B726CD9297C6596608D7C188BE044F90FAED18E934DCDBD2")})
{
    using var input=File.OpenRead(Path.Combine(fixture,"BDMV",name));
    if(Convert.ToHexString(SHA256.HashData(input))!=sha)throw new InvalidDataException("Wrong MVC fixture.");
}

var source=new ExportSource(fixture,BluRayPlaylist:0);
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
var token=timeout.Token;
var output=Directory.CreateTempSubdirectory("Reel stereo test ");
string Dest(string name)=>Path.Combine(output.FullName,name);

void Check(bool ok,string test)
{
    if(!ok)throw new Exception(test);
    Console.WriteLine("PASS "+test);
}

async Task<string> Run(string exe,params string[] args)
{
    string dir=(Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Select(d=>d.Trim().Trim('"')).First(d=>Path.IsPathFullyQualified(d) && File.Exists(Path.Combine(d,exe)));
    var start=new ProcessStartInfo(Path.Combine(dir,exe)){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
    foreach(var arg in args)start.ArgumentList.Add(arg);
    using var process=Process.Start(start)!;
    try
    {
        string result=await process.StandardOutput.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        if(process.ExitCode!=0)throw new Exception($"{exe} exited with {process.ExitCode}");
        return result;
    }
    finally { if(!process.HasExited){process.Kill(true);await process.WaitForExitAsync();} }
}

async Task<string[]> FrameHashes(string file,string crop)
{
    string text=await Run("ffmpeg.exe","-v","error","-nostdin","-i",file,"-map","0:v:0","-vf","crop="+crop,"-f","framemd5","-");
    return text.Split('\n').Where(line=>line.StartsWith("0,")).Select(line=>line.Split(',')[^1].Trim()).ToArray();
}

async Task Reject<T>(ExportSource input,string path,string label,Action<TimeSpan>? report=null,CancellationToken cancel=default) where T:Exception
{
    try { await StereoExport.RunAsync(input,path,StereoLayout.FullSbs,new ProgressSink(report ?? (_=>{})),cancel==default?token:cancel); }
    catch(T){Check(!Directory.EnumerateDirectories(output.FullName,".reel-3d-*").Any(),label);return;}
    throw new Exception("Expected rejection for "+label);
}

try
{
    foreach(var layout in Enum.GetValues<StereoLayout>())
    {
        string file=Dest(layout+".mkv");
        var reports=new List<TimeSpan>();
        await StereoExport.RunAsync(source,file,layout,new ProgressSink(reports.Add),token);
        bool sbs=layout is StereoLayout.FullSbs or StereoLayout.HalfSbs;
        using var probe=JsonDocument.Parse(await Run("ffprobe.exe","-v","error","-count_frames","-show_streams","-of","json",file));
        var streams=probe.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var video=streams.Single(track=>track.GetProperty("codec_type").GetString()=="video");
        Check(video.GetProperty("width").GetInt32()==(layout==StereoLayout.FullSbs?1280:640) &&
            video.GetProperty("height").GetInt32()==(layout==StereoLayout.FullOu?960:480) &&
            video.GetProperty("tags").GetProperty("stereo_mode").GetString()==(sbs?"left_right":"top_bottom") &&
            video.GetProperty("nb_read_frames").GetString()=="9" &&
            streams.Count(track=>track.GetProperty("codec_type").GetString()=="audio")==3 &&
            reports.Count>1 && reports[^1].TotalSeconds is >0.37 and <0.38,layout+" dimensions, stereo metadata, audio and progress");
        string[] left=await FrameHashes(file,sbs?"iw/2:ih:0:0":"iw:ih/2:0:0");
        string[] right=await FrameHashes(file,sbs?"iw/2:ih:iw/2:0":"iw:ih/2:0:ih/2");
        Check(left.Distinct().Count()==9 && right.Distinct().Count()==9 &&
            left.Zip(right).All(pair=>pair.First!=pair.Second),layout+" nine distinct pairs of moving views");
    }
    string missing=Dest("absent.mkv");
    await Reject<InvalidDataException>(source with {BluRayPlaylist=null},missing,"playlist required");
    await Reject<InvalidDataException>(source with {BluRayPlaylist=99999},missing,"no fallback on missing playlist");
    await Reject<InvalidDataException>(new ExportSource(Path.Combine(media,"BluRay"),BluRayPlaylist:0),missing,"reject 2D Blu-ray");
    string marked=Dest("marked");
    Directory.CreateDirectory(Path.Combine(marked,"AACS2"));
    await Reject<InvalidDataException>(source with {Path=marked},missing,"reject protection indicator");
    if(!File.Exists(Path.Combine(AppContext.BaseDirectory,"bdtools.exe")))
    {
        string? path=Environment.GetEnvironmentVariable("PATH");
        string cwd=Environment.CurrentDirectory;
        try
        {
            File.WriteAllText(Dest("bdtools.exe"),"This is a test marker, not an executable.");
            Environment.SetEnvironmentVariable("PATH",output.FullName);
            await Reject<InvalidDataException>(source,missing,"reject a changed bdtools binary");
            Environment.CurrentDirectory=output.FullName;
            Environment.SetEnvironmentVariable("PATH","."+Path.PathSeparator+output.FullName);
            await Reject<FileNotFoundException>(source,missing,"ignore the current directory and relative PATH entries");
        }
        finally
        {
            Environment.CurrentDirectory=cwd;
            Environment.SetEnvironmentVariable("PATH",path);
        }
    }
    using var pending=CancellationTokenSource.CreateLinkedTokenSource(token);
    await Reject<OperationCanceledException>(source,missing,"cancel during encoding and clean up",_=>pending.Cancel(),pending.Token);
    Check(!Path.Exists(missing),"no failed output published");
    string existing=Dest("occupied.mkv");
    await Reject<IOException>(source,existing,"reject racing destination",_=>{if(!File.Exists(existing))File.WriteAllText(existing,"untouched");});
    await Reject<IOException>(source,existing,"reject pre-existing destination");
    Check(File.ReadAllText(existing)=="untouched","preserve existing bytes");
}
finally { output.Delete(recursive:true); }

sealed class ProgressSink(Action<TimeSpan> action):IProgress<TimeSpan>
{
    public void Report(TimeSpan value)=>action(value);
}
