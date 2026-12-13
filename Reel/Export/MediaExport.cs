using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Reel.Optical;

namespace Reel.Export;

internal enum ExportFormat { Mkv, Mp4 }
internal sealed record ExportSource(string Path, int? DvdTitle=null, int? BluRayPlaylist=null);

internal static class MediaExport
{
    private const StringComparison IgnoreCase = StringComparison.OrdinalIgnoreCase;
    private const string Protected = "Choose an unprotected file or folder, or select a readable Blu-ray drive for MKV or MP4.";
    private const string ReadFailure = "Blu-ray read failed. Check the disc and drive. No file was saved.";
    private const string ReaderFailure = "The current AACS reader and drive couldn't decrypt this title. No file was saved.";
    private const string ReaderHint = "AACS is not active or supported by this drive.";
    // Restrict autodetection to media containers. Never open a playlist, external URL or script.
    private const string Formats = "matroska,webm,mov,mp4,m4a,3gp,3g2,mj2,avi,asf,mpeg,mpegts,mpegvideo,m4v,mjpeg," +
        "h264,hevc,av1,flv,ogg,flac,wav,aiff,ac3,eac3,dts,mp3,aac,ape,mpc,mpc8,opus,wv,caf,dv,mxf,rm,truehd";

    private static string LocalPath(string path)
    {
        if(!Path.IsPathFullyQualified(path) || path.Length<3 || !char.IsAsciiLetter(path[0]) ||
           path[1]!=':' || path.AsSpan(2).Contains(':'))
            throw new IOException("Choose a local file or folder with a drive letter.");
        return Path.GetFullPath(path);
    }

    // Validate syntax only. A network share must not be contacted while a path is being edited.
    internal static string DestinationPath(string path)
    {
        bool share=path.StartsWith(@"\\",StringComparison.Ordinal);
        string normalized=share ? path : LocalPath(path);
        var parts=normalized[(share?2:3)..].Split(Path.DirectorySeparatorChar);
        if((share && (parts.Length<3 || parts[1].Equals("PIPE",IgnoreCase) || parts[1].Equals("IPC$",IgnoreCase))) ||
           parts.Any(p=>p.Length==0 || p.EndsWith('.') || p.EndsWith(' ') || p.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
            throw new IOException(@"Choose a file on a drive or a share such as \\server\share\movie.mkv.");
        string name=parts[^1].Split('.')[0].TrimEnd().ToUpperInvariant();
        if(name is "CON" or "NUL" or "AUX" or "PRN" or "CONIN$" or "CONOUT$" ||
           (name.Length==4 && (name.StartsWith("COM") || name.StartsWith("LPT")) && char.IsDigit(name[3])))
            throw new IOException("Choose a file name that is not a Windows device name.");
        return Path.GetFullPath(normalized);
    }

    internal static bool CanReadMarkedDisc(bool physical,bool bluRay,bool stereo) => physical && bluRay && !stereo;

    internal static bool MatchesDuration(double expected,double actual) =>
        expected>0 && actual>0 && Math.Abs(expected-actual)<=1;

    // Returns true only for a physical Blu-ray requiring Reel's verified optical runtime.
    internal static bool ValidateSource(ExportSource source,bool stereo=false)
    {
        string path=LocalPath(source.Path);
        var drive=new DriveInfo(path);
        var type=drive.DriveType;
        if(type==DriveType.Network)throw new IOException("Choose local source media. Network shares are supported as destinations.");
        bool optical=type==DriveType.CDRom;
        bool disc=source.DvdTitle!=null || source.BluRayPlaylist!=null;
        if(optical && (!disc || !path.Equals(drive.Name,IgnoreCase)))
            throw new IOException("Select the disc drive. Individual optical drive files cannot be exported.");
        if(source.DvdTitle is <1 or >99 || source.BluRayPlaylist is <0 or >99999 ||
            (source.DvdTitle!=null && source.BluRayPlaylist!=null))
            throw new InvalidDataException("Choose a valid DVD title or Blu-ray playlist.");

        if(!disc && !File.Exists(path))throw new FileNotFoundException("The selected media file is no longer available.");
        var root=new DirectoryInfo(disc ? path : Path.GetDirectoryName(path)!);
        if(!root.Exists)throw new DirectoryNotFoundException("The media folder is no longer available.");
        for(var dir=root;dir!=null;dir=dir.Parent)
        {
            if(dir.Name.Equals("BDMV",IgnoreCase) || dir.Name.Equals("VIDEO_TS",IgnoreCase))
                throw new IOException("Select the complete unprotected disc folder instead of an individual disc stream.");
            if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Select the original media location directly, outside a folder link.");
        }
        bool marked=false;
        if(disc || Directory.Exists(Path.Combine(root.FullName,"BDMV")) || Directory.Exists(Path.Combine(root.FullName,"VIDEO_TS")))
        {
            foreach(string item in Directory.EnumerateFileSystemEntries(root.FullName))
            {
                string marker=Path.GetFileName(item).ToUpperInvariant();
                if(marker is "BDSVM" or "BD+" or "CPRM" or "CSS")throw new InvalidDataException(Protected);
                if(marker is not ("AACS" or "AACS2"))continue;
                if(!CanReadMarkedDisc(optical,source.BluRayPlaylist!=null,stereo))
                    throw new InvalidDataException(Protected);
                marked=true;
            }
            foreach(string part in new[]{ "VIDEO_TS","BDMV",@"BDMV\PLAYLIST",@"BDMV\STREAM" })
            {
                string item=Path.Combine(root.FullName,part);
                if(Directory.Exists(item) && File.GetAttributes(item).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Choose a complete disc structure without folder links.");
            }
        }

        if(source.DvdTitle!=null)
        {
            if(optical)DvdCopyright.RequireClear(drive.Name,drive.Name);
            if(!File.Exists(Path.Combine(path,"VIDEO_TS","VIDEO_TS.IFO")))
                throw new InvalidDataException("Choose a complete DVD folder containing VIDEO_TS.");
        }
        else if(source.BluRayPlaylist is int playlist)
        {
            if(!File.Exists(Path.Combine(path,"BDMV","index.bdmv")) ||
                !File.Exists(Path.Combine(path,"BDMV","PLAYLIST",playlist.ToString("D5",CultureInfo.InvariantCulture)+".mpls")))
                throw new InvalidDataException("The selected Blu-ray playlist is missing. Reopen the disc or folder.");
        }
        else if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Select the original media file instead of a link.");
        return marked;
    }

    private static string FindTools()
    {
        var dirs=(Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d=>d.Trim().Trim('"')).Where(Path.IsPathFullyQualified)
            .Where(d=>!Path.TrimEndingDirectorySeparator(Path.GetFullPath(d)).Equals(Environment.CurrentDirectory,IgnoreCase));
        foreach(string dir in dirs.Prepend(AppContext.BaseDirectory))
            if(File.Exists(Path.Combine(dir,"ffmpeg.exe")) && File.Exists(Path.Combine(dir,"ffprobe.exe")))
                return dir;
        throw new FileNotFoundException("Install FFmpeg with ffprobe.exe and ffmpeg.exe together on PATH or next to Reel.exe, then reopen Reel.");
    }

    // libbluray on Windows searches the executable directory and System32 for
    // optical libraries. Keep the system, the user's FFmpeg and PATH unchanged.
    private sealed class ExportTools : IDisposable
    {
        private DirectoryInfo? scratch;
        internal string Folder { get; }
        private string Scratch => (scratch??=Directory.CreateTempSubdirectory("Reel-Export-")).FullName;

        internal ExportTools(bool marked,CancellationToken token)
        {
            Folder=FindTools();
            if(!marked)return;
            if(!Discs.TrustedOpticalRuntime())
                throw new IOException("Reel's Blu-ray libraries are missing or conflict with another reader. Check the Reel installation.");
            if(Path.TrimEndingDirectorySeparator(Folder).Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),IgnoreCase))
                return;
            try
            {
                foreach(string file in new[]{"ffmpeg.exe","ffprobe.exe","libaacs.dll","libgcrypt-20.dll","libgpg-error-0.dll"})
                {
                    token.ThrowIfCancellationRequested();
                    string origin=file.EndsWith(".exe",IgnoreCase)?Folder:AppContext.BaseDirectory;
                    File.Copy(Path.Combine(origin,file),Path.Combine(Scratch,file),overwrite:false);
                }
                Folder=Scratch;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {
                Dispose();
                throw new IOException("Unable to prepare FFmpeg with Reel's optical libraries. Check temporary storage and permissions.",ex);
            }
            catch { Dispose();throw; }
        }

        internal string WriteChapters(string metadata)
        {
            string path=Path.Combine(Scratch,"chapters.ffmeta");
            using var output=new StreamWriter(File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None));
            output.Write(metadata);
            return path;
        }

        public void Dispose() => scratch?.Delete(recursive:true);
    }

    private static string[] Input(ExportSource source,bool staged=false)
    {
        string path=staged ? DestinationPath(source.Path) : LocalPath(source.Path);
        if(source.DvdTitle is int title)
            return ["-protocol_whitelist","file","-f","dvdvideo","-title",title.ToString(CultureInfo.InvariantCulture),"-i",path];
        if(source.BluRayPlaylist is int playlist)
            return ["-protocol_whitelist","bluray,file","-playlist",playlist.ToString(CultureInfo.InvariantCulture),
                "-probesize","18M","-analyzeduration","12M","-i","bluray:"+path];
        return ["-protocol_whitelist","file","-format_whitelist",Formats,"-i",path];
    }

    private sealed class MediaInfo
    {
        internal readonly List<string> Video=[], Audio=[], Subtitles=[];
        internal int Chapters;
        internal string Container="";
        internal double Duration,PrimaryVideoDuration;

        // MP4 reports seconds directly. FFmpeg writes a per-track DURATION
        // tag in Matroska with nanosecond precision (HH:MM:SS.sssssssss).
        private static double StreamSeconds(string[] fields)
        {
            foreach(string field in fields)
            {
                if(field.StartsWith("duration=",StringComparison.Ordinal) &&
                   double.TryParse(field.AsSpan(9),CultureInfo.InvariantCulture,out double seconds))
                    return seconds;
                if(field.StartsWith("tag:duration=",IgnoreCase) && field[13..].Split(':') is [var h,var m,var s] &&
                   int.TryParse(h,NumberStyles.None,CultureInfo.InvariantCulture,out int hours) &&
                   int.TryParse(m,NumberStyles.None,CultureInfo.InvariantCulture,out int minutes) && minutes<60 &&
                   double.TryParse(s,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out seconds) && seconds<60)
                    return hours*3600d+minutes*60+seconds;
            }
            return 0;
        }
        internal void Read(string line)
        {
            if(line.StartsWith("chapter|",StringComparison.Ordinal))Chapters++;
            if(line.Contains("encryption",IgnoreCase) || line.Contains("codec_tag_string=encv",IgnoreCase) ||
                line.Contains("codec_tag_string=enca",IgnoreCase))throw new InvalidDataException(Protected);
            if(line.StartsWith("stream|",StringComparison.Ordinal) && !line.Contains("attached_pic=1"))
            {
                string[] fields=line.Split('|');
                string codec=fields.FirstOrDefault(f=>f.StartsWith("codec_name=")) ?? "";
                if(line.Contains("codec_type=video"))
                {
                    if(Video.Count==0)PrimaryVideoDuration=StreamSeconds(fields);
                    Video.Add(codec);
                }
                if(line.Contains("codec_type=audio"))Audio.Add(codec);
                if(line.Contains("codec_type=subtitle"))Subtitles.Add(codec);
            }
            if(line.StartsWith("format|",StringComparison.Ordinal))
            {
                foreach(string field in line.Split('|'))
                    if(field.StartsWith("format_name="))Container=field[12..];
                    else if(field.StartsWith("duration="))
                        double.TryParse(field[9..],CultureInfo.InvariantCulture,out Duration);
            }
        }
    }

    private static async Task<MediaInfo> ProbeAsync(string tools, ExportSource source, CancellationToken token,bool staged=false)
    {
        var info=new MediaInfo();
        // Inspect packet side data throughout ordinary files. An encrypted track can start
        // well after an unencrypted lead-in. Disc structures are screened before any open.
        string[] sample=staged || source.DvdTitle!=null || source.BluRayPlaylist!=null ? ["-read_intervals","%+#256"] : [];
        await ExecuteAsync(tools,"ffprobe.exe",
            ["-v","error",..sample,"-show_entries",
             "stream=codec_type,codec_name,codec_tag_string,duration:stream_tags=duration:stream_disposition=attached_pic:stream_side_data=side_data_type:"+
             "packet_side_data=side_data_type:chapter=start_time:format=duration,format_name","-of","compact",..Input(source,staged)],
            info.Read,token,bluRay:source.BluRayPlaylist!=null);
        if(source.BluRayPlaylist!=null && info.Video.Count==0)
            throw new InvalidDataException("FFprobe found no readable video in this Blu-ray playlist.");
        if(info.Audio.Count+info.Video.Count==0)
            throw new InvalidDataException("FFmpeg found no audio or video to export.");
        return info;
    }

    internal static Task CheckInputAsync(ExportSource source, CancellationToken token) => Task.Run(async ()=>
    {
        using var tools=new ExportTools(ValidateSource(source),token);
        await ProbeAsync(tools.Folder,source,token);
    },token);

    internal static Task RunAsync(ExportSource source,string destination,ExportFormat format,
        IProgress<TimeSpan> progress,CancellationToken token) => Task.Run(async ()=>
    {
        string target=DestinationPath(destination);
        string extension=format switch
        {
            ExportFormat.Mkv=>".mkv", ExportFormat.Mp4=>".mp4",
            _=>throw new ArgumentOutOfRangeException(nameof(format))
        };
        if(!Path.GetExtension(target).Equals(extension,IgnoreCase))
            throw new IOException($"Choose a filename ending in {extension}.");
        if(Path.Exists(target))throw new IOException("That file already exists. Choose a new name.");
        string folder=Path.GetDirectoryName(target)!;
        if(!Directory.Exists(folder))throw new DirectoryNotFoundException("Choose an existing folder for the exported file.");
        bool marked=ValidateSource(source);
        using var tools=new ExportTools(marked,token);
        var timing=source.BluRayPlaylist is int playlist ? BluRayTiming.Read(source.Path,playlist) : null;
        var input=await ProbeAsync(tools.Folder,source,token);
        token.ThrowIfCancellationRequested();
        if((source.DvdTitle!=null || source.BluRayPlaylist!=null) && ValidateSource(source)!=marked)
            throw new IOException("The disc changed. Choose the new disc to continue.");

        // Stage in the destination directory so the final rename cannot overwrite a racing file.
        string temp=Path.Combine(folder,$".reel-{Guid.NewGuid():N}.part");
        bool published=false;
        try
        {
            List<string> args=["-nostdin","-hide_banner","-loglevel","error","-nostats","-n","-xerror",
                "-abort_on","empty_output","-progress","pipe:1",..Input(source)];
            if(timing is { Chapters: >0 })
                args.AddRange(["-protocol_whitelist","file","-f","ffmetadata","-i",tools.WriteChapters(timing.Metadata),"-map_chapters","1"]);
            else args.AddRange(["-map_chapters","0"]);
            if(format==ExportFormat.Mkv)
            {
                args.AddRange(["-map","0:V?","-map","0:a?","-map","0:s?","-map","0:t?","-c","copy"]);
                // Some Blu-ray transport streams have an untimed final video packet. Retain every
                // supplied timestamp. Where both are absent, advance by the preceding packet duration.
                if(source.BluRayPlaylist!=null)
                    args.AddRange(["-bsf:v",@"setts=pts=if(eq(PTS\,NOPTS)\,if(eq(DTS\,NOPTS)\,PREV_OUTDTS+PREV_OUTDURATION\,DTS)\,PTS):dts=if(eq(DTS\,NOPTS)\,PREV_OUTDTS+PREV_OUTDURATION\,DTS)"]);
                args.AddRange(["-f","matroska",temp]);
            }
            else
            {
                // dvdvideo emits time markers without titles. MP4 needs a label for
                // each marker to generate a valid QuickTime chapter track.
                if(source.DvdTitle!=null)
                    for(int i=0;i<input.Chapters;i++)args.AddRange([$"-metadata:c:{i}",$"title=Chapter {i+1}"]);
                if(input.Video.Count>0)
                    args.AddRange(["-map","0:V:0","-c:v","libx264","-preset","veryfast","-crf","20",
                        "-vf","pad=ceil(iw/2)*2:ceil(ih/2)*2","-pix_fmt","yuv420p"]);
                args.AddRange(["-map","0:a?","-c:a","aac","-b:a","192k","-movflags","+faststart","-f","mp4",temp]);
            }
            await ExecuteAsync(tools.Folder,"ffmpeg.exe",args,line=>
            {
                if(line.StartsWith("out_time_us=") && long.TryParse(line.AsSpan(12),out long us) &&
                   us>=0 && us<=TimeSpan.MaxValue.Ticks/10)progress.Report(TimeSpan.FromTicks(us*10));
            },token,bluRay:timing!=null);
            var result=await ProbeAsync(tools.Folder,new ExportSource(temp),token,staged:true);
            // A complete soundtrack can mask missing video at the end of a Blu-ray.
            if(timing!=null && (!MatchesDuration(timing.Seconds,result.Duration) ||
                                !MatchesDuration(timing.Seconds,result.PrimaryVideoDuration)))
                throw new InvalidDataException(ReadFailure);
            bool matches=format==ExportFormat.Mkv
                ? result.Container.StartsWith("matroska") && result.Video.SequenceEqual(input.Video) && result.Audio.SequenceEqual(input.Audio)
                  && result.Subtitles.SequenceEqual(input.Subtitles)
                : result.Container.Split(',').Contains("mp4") && result.Video.Count==Math.Min(input.Video.Count,1) &&
                  result.Video.All(c=>c=="codec_name=h264") && result.Audio.Count==input.Audio.Count &&
                  result.Audio.All(c=>c=="codec_name=aac");
            if(!matches || result.Duration<=0 || !double.IsFinite(result.Duration) || result.Chapters!=(timing?.Chapters??input.Chapters))
                throw new InvalidDataException("The exported file failed validation. Try another format.");
            token.ThrowIfCancellationRequested();
            File.Move(temp,target,overwrite:false);
            published=true;
        }
        finally { if(!published)File.Delete(temp); }
    },token);

    // Some libbluray read errors become EOF in FFmpeg even with -xerror.
    // Translate known diagnostics without exposing paths or library internals.
    internal static string? DiscError(string line)
    {
        if(line.Contains("AACS not active",IgnoreCase))return ReaderHint;
        if(line.Contains("No usable AACS",IgnoreCase) || line.Contains("install and configure libaacs",IgnoreCase))
            return "No compatible AACS reader is available. Check Reel's optical libraries.";
        if(line.Contains("Unable decrypt unit",IgnoreCase) || line.Contains("Unable to decrypt",IgnoreCase) ||
            line.Contains("decryption failed",IgnoreCase) || line.Contains("aacs_open() failed",IgnoreCase) ||
            line.Contains("can't decrypt this media",IgnoreCase) || line.Contains("seems to be encrypted",IgnoreCase))
            return ReaderFailure;
        if(line.Contains("Read past EOF",IgnoreCase) || line.Contains("Skipping broken unit",IgnoreCase) ||
           line.Contains("m2ts filter error",IgnoreCase) || line.Contains("Unable to seek clip",IgnoreCase) ||
           line.Contains("Input/output error",IgnoreCase) || line.Contains("Packet corrupt",IgnoreCase) ||
           (line.Contains("Read unit at",IgnoreCase) && line.Contains("failed",IgnoreCase)) ||
           (line.Contains("bytes at ",IgnoreCase) && line.Contains("requested ",IgnoreCase)))
            return ReadFailure;
        return null;
    }

    private static async Task ExecuteAsync(string tools,string name,IEnumerable<string> args,
        Action<string> read,CancellationToken token,bool bluRay=false)
    {
        token.ThrowIfCancellationRequested();
        using var child=new Process{StartInfo=new ProcessStartInfo(Path.Combine(tools,name))
        {
            WorkingDirectory=tools,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true
        }};
        foreach(var arg in args)child.StartInfo.ArgumentList.Add(arg);
        child.StartInfo.Environment.Remove("FFREPORT");
        try { child.Start(); }
        catch(Win32Exception ex){throw new IOException($"Cannot start {name}. Check your FFmpeg installation.",ex);}
        void Terminate()
        {
            // Only our FFmpeg or FFprobe process, launched directly without a shell.
            try { child.Kill(); }
            catch(InvalidOperationException) { }
            catch(Win32Exception) when(child.HasExited) { }
        }
        using var cancel=token.Register(Terminate);
        string? failure=null,discFailure=null,discHint=null;
        async Task ReadErrors()
        {
            while(await child.StandardError.ReadLineAsync() is string line)
            {
                if(bluRay && DiscError(line) is string reason)
                {
                    // libaacs mmc.c permits a successful Windows read after this diagnostic.
                    if(reason==ReaderHint)discHint=reason;
                    else if(discFailure is null or ReadFailure)discFailure=reason;
                    continue;
                }
                if(line.Contains("is encrypted",IgnoreCase) || line.Contains("encrypted stream",IgnoreCase) ||
                   line.Contains("decryption failed",IgnoreCase))
                    failure=Protected;
                else if(line.Contains("Unknown encoder",IgnoreCase) || line.Contains("Unknown input format",IgnoreCase) ||
                        line.Contains("Protocol not found",IgnoreCase) || line.Contains("Option not found",IgnoreCase))
                    failure??="Install a full FFmpeg build with libx264, dvdvideo and Blu-ray support.";
                else if(line.Contains("No space left",IgnoreCase))
                    failure??="There is not enough space at the destination.";
            }
        }
        Task errors=ReadErrors();
        try
        {
            while(await child.StandardOutput.ReadLineAsync() is string line)read(line);
        }
        catch { Terminate();throw; }
        finally
        {
            await child.WaitForExitAsync();
            await errors;
        }
        token.ThrowIfCancellationRequested();
        if(discFailure!=null)throw new IOException(discFailure);
        if(child.ExitCode!=0 || failure==Protected)
            throw new IOException(failure ?? discHint ?? (name=="ffprobe.exe"
                ? "FFprobe could not read this source. Check the title, file or FFmpeg build."
                : "FFmpeg could not finish the export. Check the destination and try another format."));
    }
}
