using System.Diagnostics;
using System.Text.Json;
using Reel.Export;

// Test only generated, local, silent media. No optical drive access.
if(args.Length!=1)throw new ArgumentException("Supply an absolute path to the generated media directory.");
string media=Path.GetFullPath(args[0]);
string Fixture(string name)=>Path.Combine(media,name);
if(new DriveInfo(media).DriveType!=DriveType.Fixed ||
    File.ReadAllText(Fixture("Broken.mp4")).Trim()!="Reel test fixture: deliberately invalid data.")
    throw new ArgumentException("Expected the generated fixture directory on a fixed disk.");

using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
var token=timeout.Token;
var output=Directory.CreateTempSubdirectory("Reel-Export-");
string Dest(string name)=>Path.Combine(output.FullName,name);

void Expect(bool condition,string label)
{
    if(!condition)throw new Exception(label);
    Console.WriteLine("PASS "+label);
}

async Task<string> Run(string tool,params string[] arguments)
{
    string dir=(Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Select(d=>d.Trim().Trim('"')).First(d=>Path.IsPathFullyQualified(d) && File.Exists(Path.Combine(d,tool)));
    var start=new ProcessStartInfo(Path.Combine(dir,tool)){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
    foreach(var arg in arguments)start.ArgumentList.Add(arg);
    using var p=Process.Start(start)!;
    using var cancel=token.Register(()=>{if(!p.HasExited)p.Kill(true);});
    string text=await p.StandardOutput.ReadToEndAsync();
    await p.WaitForExitAsync();
    if(p.ExitCode!=0)throw new Exception($"{tool} exited with {p.ExitCode}");
    return text;
}

async Task Export(ExportSource source,string filename,ExportFormat format,string streams,int chapters,double duration)
{
    TimeSpan elapsed=TimeSpan.Zero;
    string dest=Dest(filename);
    await MediaExport.RunAsync(source,dest,format,new Callback(value=>elapsed=value),token);
    string json=await Run("ffprobe.exe","-v","error","-show_entries",
        "stream=codec_name,codec_type:chapter=start_time:format=duration","-of","json",dest);
    using var doc=JsonDocument.Parse(json);
    var root=doc.RootElement;
    var codecs=root.GetProperty("streams").EnumerateArray()
        .Where(s=>s.GetProperty("codec_type").GetString()!="data")
        .Select(s=>s.GetProperty("codec_name").GetString());
    string actual=string.Join(",",codecs);
    double seconds=double.Parse(root.GetProperty("format").GetProperty("duration").GetString()!,System.Globalization.CultureInfo.InvariantCulture);
    int count=root.GetProperty("chapters").GetArrayLength();
    Expect(streams==actual && chapters==count && Math.Abs(seconds-duration)<1 && elapsed.TotalSeconds>duration-1,
        $"{filename} codecs={actual}, chapters={count}, duration={seconds:F3}, progress={elapsed.TotalSeconds:F3}");
    await Run("ffmpeg.exe","-v","error","-nostdin","-xerror","-i",dest,"-t","0.25","-enc_time_base:v","demux","-f","null","-");
    Expect(true,filename+" decodes");
}

async Task Reject(ExportSource source,string name,string expected)
{
    try { await MediaExport.RunAsync(source,Dest("reject.mkv"),ExportFormat.Mkv,new Callback(_=>{}),token); }
    catch(Exception e) when(e is IOException or InvalidDataException)
    {
        Expect(e.Message.Contains(expected,StringComparison.OrdinalIgnoreCase) && !File.Exists(Dest("reject.mkv")),
            name+" rejected: "+e.Message);
        return;
    }
    throw new Exception("Unexpected export from "+name);
}

try
{
    const string share=@"\\nas\Movies\Café #1.mkv";
    Expect(MediaExport.DestinationPath(share)==share,"UNC syntax only, no network I/O");
    foreach(string invalid in new[]{@"\\?\C:\temp\video.mp4",@"\\.\pipe\file.mp4",@"\\nas\pipe\stream.mkv",
        @"\\nas\Movies\movie.mkv:ads",@"C:\temp\movie.mkv:ads","file:///c:/test.mp4","https://example.invalid",
        "relative.mp4",@"\\nas\Movies",@"C:\temp\nul.mp4"})
    {
        try { MediaExport.DestinationPath(invalid);throw new Exception("Accepted "+invalid); }
        catch(IOException) { }
    }
    Expect(true,"reject device paths, streams, URLs, relative paths and missing file names");
    var mkv=new ExportSource(Fixture("Chapters.mkv"));
    await Export(mkv,"Chapter test #1.mkv",ExportFormat.Mkv,"h264,aac,ac3,subrip",4,92);
    await Export(mkv,"Chapter test #2.mp4",ExportFormat.Mp4,"h264,aac,aac",4,92);
    await Export(new(Fixture("Formats/Café #1.mov")),"Café & #1.mp4",ExportFormat.Mp4,"h264,aac",0,12);
    await Export(new(Fixture("Silence.flac")),"Music.mp4",ExportFormat.Mp4,"aac",0,64);
    await Export(new(Fixture("DVD"),DvdTitle:2),"DVD.mkv",ExportFormat.Mkv,"mpeg2video,ac3,ac3",2,24);
    await Export(new(Fixture("DVD"),DvdTitle:2),"DVD.mp4",ExportFormat.Mp4,"h264,aac,aac",2,24);
    await Export(new(Fixture("BluRay"),BluRayPlaylist:0),"BluRay.mkv",ExportFormat.Mkv,"h264,ac3",0,192);
    await Export(new(Fixture("UHD-BD"),BluRayPlaylist:0),"UHD.mkv",ExportFormat.Mkv,"hevc,ac3",0,192);

    await Reject(new(Fixture("Broken.mp4")),"damaged input","FFprobe");
    await Reject(new(Fixture("BluRay"),BluRayPlaylist:2),"absent playlist","missing");
    await Reject(new(Fixture("DVD"),DvdTitle:0),"invalid title","valid DVD");
    await Reject(new(Fixture("DVD/VIDEO_TS/VTS_01_1.VOB")),"raw DVD stream","disc stream");
    await Reject(new(Fixture("BluRay/BDMV/STREAM/00000.m2ts")),"raw Blu-ray stream","disc stream");
    var marked=Directory.CreateDirectory(Dest("marked"));
    Directory.CreateDirectory(Path.Combine(marked.FullName,"AACS"));
    await Reject(new(marked.FullName,BluRayPlaylist:0),"protected folder","unprotected");
    string encrypted=Dest("test.mp4");
    // All-zero test values encrypt a second of the original synthetic animation.
    await Run("ffmpeg.exe","-v","error","-nostdin","-n","-i",Fixture("Sample.mp4"),"-t","1","-c","copy",
        "-encryption_scheme","cenc-aes-ctr","-encryption_key",new string('0',32),"-encryption_kid",new string('0',32),encrypted);
    await Reject(new(encrypted),"protected file","unprotected");

    string conflict=Dest("reject.mkv");
    File.WriteAllText(conflict,"existing");
    try {await MediaExport.RunAsync(mkv,conflict,ExportFormat.Mkv,new Callback(_=>{}),token); throw new Exception("Overwrite");}
    catch(IOException){Expect(File.ReadAllText(conflict)=="existing","no overwrite");}
    File.Delete(conflict);
    var competing=new Callback(_=>{if(!File.Exists(conflict))File.WriteAllText(conflict,"later");});
    try {await MediaExport.RunAsync(mkv,conflict,ExportFormat.Mkv,competing,token); throw new Exception("Overwrite race");}
    catch(IOException){Expect(File.ReadAllText(conflict)=="later","no overwrite when target appears during export");}
    using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
    string cancelFile=Dest("canceled.mp4");
    try {await MediaExport.RunAsync(mkv,cancelFile,ExportFormat.Mp4,new Callback(_=>stop.Cancel()),stop.Token);throw new Exception("Cancel ignored");}
    catch(OperationCanceledException){Expect(stop.IsCancellationRequested && !File.Exists(cancelFile),"mid-export cancellation");}
    Expect(!output.EnumerateFiles("*.part").Any(),"no partial files left");
}
finally
{
    // Only the unique directory returned by CreateTempSubdirectory above.
    output.Delete(true);
}

sealed class Callback(Action<TimeSpan> action):IProgress<TimeSpan>
{
    public void Report(TimeSpan elapsed)=>action(elapsed);
}
