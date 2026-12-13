using Reel.Optical;

namespace Reel;

internal record Item(string Path, string Name, DiscSource? Disc=null, long[]? DvdLengths=null)
{
    internal string? OpticalRoot {get;init;}
}

internal static class Sources
{
    private const string Media="3g2 3gp aac ac3 aif aiff ape asf au av1 avi avs caf cda dts dv eac3 flac flv h264 h265 hevc m1v m2p m2t m2ts m2v m4a m4b m4v mid mka mkv mov mp2 mp3 mp4 mpc mpe mpeg mpg mpv mts mxf ogg oga ogm ogv opus ra ram rm rmvb spx tak thd ts tta vob wav webm wma wmv wv";
    private const string Subs="ass idx srt ssa sub vtt smi ttml";
    private static string Pattern(string list)=>string.Join(';',list.Split(' ').Select(key=>"*."+key));
    internal static string Filter(bool subtitle)=>subtitle ?
        $"Subtitles|{Pattern(Subs)}|All files|*.*" : $"Video and audio|{Pattern(Media)};*.ifo;*.bdmv|All files|*.*";
    private static readonly HashSet<string> MediaExt=new(Media.Split(' '),StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> SubExt=new(Subs.Split(' '),StringComparer.OrdinalIgnoreCase);
    private static string Ext(string path)=>Path.GetExtension(path).TrimStart('.');
    internal static bool Subtitle(string path)=>SubExt.Contains(Ext(path));

    // Run on a worker only. Folder opens queue the immediate files in natural filename order.
    internal static List<Item> Resolve(IEnumerable<string> paths,CancellationToken cancel,
        string[]? opticalDrives=null,Action<ProbeStep>? step=null)
    {
        var items=new List<Item>();
        var drives=opticalDrives??Discs.Drives();
        void Report(ProbeStep point)
        {
            cancel.ThrowIfCancellationRequested();
            step?.Invoke(point);
        }
        foreach(var input in paths)
        {
            cancel.ThrowIfCancellationRequested();
            string path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
            string? drive=drives.FirstOrDefault(d=>path.StartsWith(d,StringComparison.OrdinalIgnoreCase));
            if(drive!=null)
            {
                string rest=path[drive.Length..];
                if(rest=="" || rest.Split('\\')[0].ToUpperInvariant() is "BDMV" or "VIDEO_TS" || Ext(path).Equals("cda",StringComparison.OrdinalIgnoreCase))
                {
                    AddDisc(items,drive,Report,cancel);
                    continue;
                }
            }
            if(Directory.Exists(path))
            {
                if(Discs.LooksLikeDiscFolder(path)){AddDisc(items,path,Report,cancel);continue;}
                var folderItems=new List<Item>();
                foreach(string file in Directory.EnumerateFiles(path))
                {
                    cancel.ThrowIfCancellationRequested();
                    if(MediaExt.Contains(Ext(file)))folderItems.Add(new Item(file,Path.GetFileName(file)){OpticalRoot=drive});
                }
                folderItems.Sort((a,b)=>string.Compare(a.Name,b.Name,System.Globalization.CultureInfo.CurrentCulture,
                    System.Globalization.CompareOptions.NumericOrdering|System.Globalization.CompareOptions.IgnoreCase));
                items.AddRange(folderItems);
            }
            else if(Path.GetFileName(path).ToUpperInvariant() is "VIDEO_TS.IFO" or "INDEX.BDMV" or "INDEX.BDM" or "MOVIEOBJECT.BDMV")
                AddDisc(items,path,Report,cancel);
            else if(File.Exists(path))items.Add(new Item(path,Path.GetFileName(path)){OpticalRoot=drive});
            else throw new FileNotFoundException("The selected file or folder is missing or inaccessible.");
        }
        if(items.Count==0) throw new InvalidDataException("No playable files here. Select a folder containing videos or music, or choose Open file.");
        return items;
    }

    private static void AddDisc(List<Item> items,string path,Action<ProbeStep> step,CancellationToken cancel)
    {
        DiscSource disc=Discs.Probe(path,step);
        if(string.IsNullOrEmpty(disc.Mrl))
            throw new InvalidDataException($"{disc.Label}  ·  "+(disc.Warning??"This disc requires a licensed player."));
        disc=TitleAccess.Check(disc,step,cancel);
        string? drive=disc.IsPhysical ? disc.Root:null;
        if(disc.Kind==DiscKind.AudioCd)
        {
            for(int i=1;i<=disc.AudioTrackCount;i++)
                items.Add(new Item(disc.Root,$"{disc.Label}  ·  Track {i:00}",disc.ForAudioTrack(i)) {OpticalRoot=drive});
            return;
        }
        long[]? lengths=disc.Kind==DiscKind.Dvd ? DvdTitles.ReadDurations(disc.Root) : null;
        items.Add(new Item(disc.Root,disc.Label,disc,lengths) {OpticalRoot=drive});
    }
}

