using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using Reel.Export;
using Reel.Optical;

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
    if(source.BluRayPlaylist!=null)
    {
        var starts=root.GetProperty("chapters").EnumerateArray().Select(c=>
            double.Parse(c.GetProperty("start_time").GetString()!,System.Globalization.CultureInfo.InvariantCulture));
        Expect(starts.Select((t,i)=>Math.Abs(t-i*48)<0.05).All(match=>match),
            filename+" playlist marks at 0, 48, 96 and 144 seconds");
    }
    await Run("ffmpeg.exe","-v","error","-nostdin","-xerror","-i",dest,"-t","0.25","-enc_time_base:v","demux","-f","null","-");
    Expect(true,filename+" decodes");
}

async Task Reject(ExportSource source,string name,string expected,ExportFormat format=ExportFormat.Mkv)
{
    string target=Dest(format==ExportFormat.Mkv?"reject.mkv":"reject.mp4");
    try { await MediaExport.RunAsync(source,target,format,new Callback(_=>{}),token); }
    catch(Exception e) when(e is IOException or InvalidDataException)
    {
        Expect(e.Message.Contains(expected,StringComparison.OrdinalIgnoreCase) && !File.Exists(target),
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

    // Both clips start at a nonzero timestamp. The second clip reuses the same
    // clock range, so chapter times must include the duration of the first clip.
    byte[] playlistBytes=File.ReadAllBytes(Fixture("BluRay/BDMV/PLAYLIST/00000.mpls"));
    int table=(int)BinaryPrimitives.ReadUInt32BigEndian(playlistBytes.AsSpan(8));
    int marks=(int)BinaryPrimitives.ReadUInt32BigEndian(playlistBytes.AsSpan(12));
    int itemOffset=table+10;
    int span=BinaryPrimitives.ReadUInt16BigEndian(playlistBytes.AsSpan(itemOffset))+2;
    byte[] multi=[..playlistBytes[..marks],..playlistBytes[itemOffset..(itemOffset+span)],..playlistBytes[marks..]];
    BinaryPrimitives.WriteUInt32BigEndian(multi.AsSpan(table),(uint)(marks+span-table-4));
    BinaryPrimitives.WriteUInt16BigEndian(multi.AsSpan(table+6),2);
    marks+=span;
    BinaryPrimitives.WriteUInt32BigEndian(multi.AsSpan(12),(uint)marks);
    BinaryPrimitives.WriteUInt16BigEndian(multi.AsSpan(marks+8+14*2),1);
    multi[marks+7+14*3]=2; // link mark, not a chapter
    var joined=BluRayTiming.Parse(multi);
    Expect(joined.Seconds==384 && joined.Chapters==3 && joined.Metadata.Contains("START=12960000\nEND=17280000"),
        "seamless playlist uses clip-relative offsets and ignores link marks");
    for(int n=0;n<multi.Length;n++)
    {
        try { BluRayTiming.Parse(multi.AsSpan(0,n));throw new Exception("Truncated playlist accepted"); }
        catch(InvalidDataException) { }
    }
    Expect(true,"truncated playlist sections rejected at every byte boundary");
    BinaryPrimitives.WriteUInt16BigEndian(multi.AsSpan(marks+8),2);
    try { BluRayTiming.Parse(multi);throw new Exception("Missing clip accepted"); }
    catch(InvalidDataException) { Expect(true,"invalid chapter clip reference rejected"); }

    // Simulate source classification only. No drive handle or real disc required.
    Expect(MediaExport.CanReadMarkedDisc(physical:true,bluRay:true,stereo:false),
        "physical Blu-ray may try the configured 2D reader");
    Expect(!MediaExport.CanReadMarkedDisc(physical:true,bluRay:true,stereo:true) &&
           !MediaExport.CanReadMarkedDisc(physical:false,bluRay:true,stereo:false) &&
           !MediaExport.CanReadMarkedDisc(physical:true,bluRay:false,stereo:false),
        "no marked 3D titles, folders or DVDs in the Blu-ray reader");
    Expect(!File.Exists(Path.Combine(AppContext.BaseDirectory,"libaacs.dll")) && !Discs.TrustedOpticalRuntime(),
        "missing optical reader is unavailable");
    try
    {
        DvdCopyright.Validate("mock","DVD",new() { Length=6, CopyrightProtectionType=1 },8);
        throw new Exception("CSS descriptor accepted");
    }
    catch(ProtectedDvdException e){Expect(e.ProtectionReported,"physical CSS descriptor still declined");}
    Expect(MediaExport.MatchesDuration(192,192.03) && !MediaExport.MatchesDuration(192,47.959) &&
           !MediaExport.MatchesDuration(192,200) && !MediaExport.MatchesDuration(192,double.NaN) &&
           !MediaExport.MatchesDuration(double.NaN,192) && !MediaExport.MatchesDuration(0,0),
        "duration check accepts rounding and rejects short, long or unknown durations");
    foreach(var (line,message) in new[]{
        ("Read past EOF !","Blu-ray read failed"),
        ("Read unit at 12345 failed !","Blu-ray read failed"),
        ("Skipping broken unit","Blu-ray read failed"),
        ("m2ts filter error","Blu-ray read failed"),
        ("Unable decrypt unit","AACS"),
        ("No usable AACS libraries found","No compatible AACS reader"),
        ("AACS not active or supported by the drive","AACS")})
    {
        string? error=MediaExport.DiscError("private-test-path/bluray.c:123: "+line);
        Expect(error!=null && error.Contains(message,StringComparison.OrdinalIgnoreCase) &&
               !error.Contains("private-test-path"),"redacted diagnostic for "+line);
    }
    Expect(MediaExport.DiscError("00000.m2ts: no timestamp for SPN 0 (got 0).")==null,
        "benign generated playlist message accepted");

    var mkv=new ExportSource(Fixture("Chapters.mkv"));
    await Export(mkv,"Chapter test #1.mkv",ExportFormat.Mkv,"h264,aac,ac3,subrip",4,92);
    await Export(mkv,"Chapter test #2.mp4",ExportFormat.Mp4,"h264,aac,aac",4,92);
    await Export(new(Fixture("Formats/Café #1.mov")),"Café & #1.mp4",ExportFormat.Mp4,"h264,aac",0,12);
    await Export(new(Fixture("Silence.flac")),"Music.mp4",ExportFormat.Mp4,"aac",0,64);
    string shortInput=Dest("short.mp4");
    await Run("ffmpeg.exe","-v","error","-nostdin","-n","-i",Fixture("Sample.mp4"),
        "-map","0:v:0","-t","0.5","-c","copy",shortInput);
    await Export(new(shortInput),"brief.mkv",ExportFormat.Mkv,"h264",0,0.5);
    await Export(new(Fixture("DVD"),DvdTitle:2),"DVD.mkv",ExportFormat.Mkv,"mpeg2video,ac3,ac3",2,24);
    await Export(new(Fixture("DVD"),DvdTitle:2),"DVD.mp4",ExportFormat.Mp4,"h264,aac,aac",2,24);
    var bluRay=new ExportSource(Fixture("BluRay"),BluRayPlaylist:0);
    await Export(bluRay,"BluRay.mkv",ExportFormat.Mkv,"h264,ac3",4,192);
    await Export(bluRay,"BluRay.mp4",ExportFormat.Mp4,"h264,aac",4,192);
    await Export(new(Fixture("UHD-BD"),BluRayPlaylist:0),"UHD.mkv",ExportFormat.Mkv,"hevc,ac3",4,192);
    string? path=Environment.GetEnvironmentVariable("PATH");
    try
    {
        Environment.SetEnvironmentVariable("PATH",null);
        await Reject(bluRay,"missing FFmpeg pair","FFmpeg");
    }
    finally { Environment.SetEnvironmentVariable("PATH",path); }

    await Reject(new(Fixture("Broken.mp4")),"damaged input","FFprobe");
    await Reject(new(Fixture("BluRay"),BluRayPlaylist:2),"absent playlist","missing");
    await Reject(new(Fixture("DVD"),DvdTitle:0),"invalid title","valid DVD");
    await Reject(new(Fixture("DVD/VIDEO_TS/VTS_01_1.VOB")),"raw DVD stream","disc stream");
    await Reject(new(Fixture("BluRay/BDMV/STREAM/00000.m2ts")),"raw Blu-ray stream","disc stream");
    await Reject(new(Fixture("BluRay/BDMV/PLAYLIST/00000.mpls")),"individual playlist","disc stream");
    var testDisc=new ExportSource(Dest("disc"),BluRayPlaylist:0);
    foreach(string relative in new[]{"index.bdmv","MovieObject.bdmv","PLAYLIST/00000.mpls",
            "CLIPINF/00000.clpi","STREAM/00000.m2ts"})
    {
        string file=Path.Combine(testDisc.Path,"BDMV",relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.Copy(Fixture("BluRay/BDMV/"+relative),file);
    }
    foreach(string marker in new[]{"AACS","AACS2","BDSVM","BD+","CSS","CPRM"})
    {
        var marked=Directory.CreateDirectory(Path.Combine(testDisc.Path,marker));
        await Reject(testDisc,marker+" folder","unprotected");
        if(marker=="AACS2")
        {
            string stereo=Dest("stereo.mkv");
            try
            {
                await StereoExport.RunAsync(testDisc,stereo,StereoLayout.FullSbs,new Callback(_=>{}),token);
                throw new Exception("Marked stereo folder accepted");
            }
            catch(InvalidDataException e)
            {
                Expect(e.Message.Contains("unprotected",StringComparison.OrdinalIgnoreCase) && !File.Exists(stereo),
                    "marked stereo folder rejected before encoder launch");
            }
        }
        marked.Delete();
    }
    // Keep every packet but lengthen this fixture's only play item by eight
    // seconds. FFmpeg 8.0.1 finishes successfully without any read error.
    string playlist=Path.Combine(testDisc.Path,"BDMV","PLAYLIST","00000.mpls");
    byte[] original=File.ReadAllBytes(playlist);
    byte[] longer=original.ToArray();
    int item=BinaryPrimitives.ReadInt32BigEndian(longer.AsSpan(8))+12;
    int end=BinaryPrimitives.ReadInt32BigEndian(longer.AsSpan(item+16));
    BinaryPrimitives.WriteInt32BigEndian(longer.AsSpan(item+16),end+8*45000);
    File.WriteAllBytes(playlist,longer);
    await Reject(testDisc,"playlist longer than its stream","Blu-ray read failed");
    File.WriteAllBytes(playlist,original);
    // Keep all 192 seconds of audio, PCR and playlist marks. Replace only the
    // video payload packets after frame 1,152 (48 seconds) with TS null packets.
    string stream=Path.Combine(testDisc.Path,"BDMV","STREAM","00000.m2ts");
    byte[] transport=File.ReadAllBytes(stream);
    int pictures=0;
    for(int n=4;n<transport.Length;n+=192)
    {
        if(transport[n]!=0x47)throw new InvalidDataException("Expected 192-byte M2TS packets.");
        int pid=((transport[n+1]&0x1f)<<8)|transport[n+2];
        if(pid!=0x1011 || (transport[n+3]&0x10)==0)continue;
        if((transport[n+1]&0x40)!=0)pictures++;
        if(pictures<=1152)continue;
        transport[n+1]=0x1f;
        transport[n+2]=0xff;
        transport[n+3]=0x10;
        transport.AsSpan(n+4,184).Fill(0xff);
    }
    Expect(pictures==4608,"generated Blu-ray has one video PES start for each frame");
    File.WriteAllBytes(stream,transport);
    foreach(var format in new[]{ExportFormat.Mkv,ExportFormat.Mp4})
        await Reject(testDisc,format+" missing video tail with full audio","Blu-ray read failed",format);
    File.Copy(Fixture("BluRay/BDMV/STREAM/00000.m2ts"),stream,overwrite:true);
    // FFmpeg 8.0.1 returned zero for this cut and wrote a 47.959 s movie
    // despite the unchanged 192 s playlist. Only modify the disposable copy.
    using(var clip=File.OpenWrite(stream))
        clip.SetLength(2146L*6144);
    await Reject(testDisc,"truncated Blu-ray","Blu-ray read failed");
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
    foreach(var source in new[]{mkv,bluRay})
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        string cancelFile=Dest("canceled.mp4");
        try {await MediaExport.RunAsync(source,cancelFile,ExportFormat.Mp4,new Callback(_=>stop.Cancel()),stop.Token);throw new Exception("Cancel ignored");}
        catch(OperationCanceledException)
        {
            Expect(stop.IsCancellationRequested && !token.IsCancellationRequested && !File.Exists(cancelFile),
                "mid-export cancellation for "+Path.GetFileName(source.Path));
        }
    }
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
