using System.Diagnostics;
using Reel.Optical;
using Reel.Playback;

namespace Reel;

// Separate from LibVLC's worker. A pending Windows read can block even a
// native status request. The UI can still show progress and honor Ctrl+S.
internal sealed class DiscStartup
{
    internal const int ProbeLimitMs=15_000, StreamLimitMs=8_000, TotalLimitMs=25_000;
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private readonly List<string> events=[];
    private volatile string? step;
    private long? titleAt,pauseAt;
    private long pausedMs;
    private bool engineSeen,tracksSeen,decoded,read;
    private DiscKind kind;
    private bool driveInactive,server;

    internal long Elapsed=>clock.ElapsedMilliseconds;
    internal bool Started=>step!=null;

    private void Mark(string value)
    {
        lock(events)events.Add($"{Elapsed,6} ms  {value}");
    }

    internal void Probing(ProbeStep point)
    {
        string next=point switch
        {
            ProbeStep.Release=>"Waiting for the previous disc read to finish",
            ProbeStep.Drive=>"Waiting for the optical drive",
            ProbeStep.Volume=>"Reading the disc label",
            ProbeStep.Index=>"Reading the disc index",
            ProbeStep.Reader=>"Checking Blu-ray playback support",
            ProbeStep.DriveFeatures=>"Checking drive features",
            ProbeStep.Dvd=>"Checking DVD titles",
            _=>"Reading the CD track list"
        };
        if(step==next)return;
        Mark(point.ToString());
        step=next;
    }

    internal void Open(DiscSource source)
    {
        kind=source.Kind;
        server=source.PlaybackServer;
        if(server)Mark("MakeMKV playback server");
        if(source.FreshTitle)Mark("Direct Blu-ray reader");
        driveInactive=source.DriveAacsCurrent==false;
        if(source.DriveAacsCurrent is bool current)Mark($"Drive AACS active={current}");
        Mark($"Opening {kind}, physical={source.IsPhysical}, protection markers={source.HasProtectionIndicators}");
        step=server?"Opening Blu-ray with MakeMKV":"Reading titles";
    }

    internal bool HasOutput(PlaybackState s) =>
        s.DisplayedPictures>0 || (!s.HasVideo && s.DecodedVideo==0 && s.DecodedAudio>1 && s.Time>0);

    internal (string stage,string? failure) Check(long ms, bool resolving, bool engineReady,PlaybackState s)
    {
        if(engineReady && !engineSeen){engineSeen=true;Mark("Playback engine ready");}
        if(resolving)
        {
            string stage=step??"Checking the drive";
            return (stage,ms<ProbeLimitMs?null:
                $"{stage} timed out after {ms/1000} seconds. Windows hasn't finished the disc check. Check the drive connection or close any other player using it.");
        }
        // A pause before the first frame must not spend the startup budget.
        if(s.Status=="Paused")pauseAt??=ms;
        else if(pauseAt is long start){pausedMs+=ms-start;pauseAt=null;}
        ms=(pauseAt??ms)-pausedMs;
        bool tracks=s.HasVideo || s.AudioTracks.Any(t=>t.Id>=0);
        if(!titleAt.HasValue && (s.Titles.Count>0 || s.Chapters.Count>0 || s.Status=="Playing"))
        {
            titleAt=ms;
            Mark($"Title opened, titles={s.Titles.Count}, chapters={s.Chapters.Count}");
        }
        if(!read && s.InputBytes>0){read=true;Mark("Stream input received");}
        if(!tracksSeen && tracks){tracksSeen=true;Mark("Tracks detected");}
        // A header can increment both decoder counters once without any frames.
        if(!decoded && s.DecodedVideo>1){decoded=true;Mark("Video decoded");}
        string current=!engineReady?"Starting the playback engine":
            decoded?"Waiting for the first picture":tracksSeen?"Decoding the first frame":
            titleAt.HasValue?"Waiting for audio and video":kind==DiscKind.AudioCd?"Opening the audio track":step??"Reading titles";
        if(s.Status=="Paused")return ("Paused",null);
        bool noStream=kind==DiscKind.BluRay && titleAt.HasValue && ms-titleAt.Value>=StreamLimitMs &&
            !tracksSeen && !decoded && s.DecodedAudio<=1;
        if(ms<TotalLimitMs && !noStream)return (current,null);
        string message=s.StartupHint ?? (current switch
        {
            _ when !engineReady=>"The playback engine didn't finish starting. Check that the complete Reel folder is installed.",
            _ when decoded=>"Reel decoded video but couldn't display the first picture. Check the graphics driver and display connection.",
            _ when tracksSeen=>"Reel found media tracks but the decoder didn't start playback. Check the selected title and codec support.",
            _ when !titleAt.HasValue && server=>"MakeMKV did not return a Blu-ray title in time. Check its evaluation or license and whether the drive is busy.",
            _ when !titleAt.HasValue=>"Reel couldn't open a title in time. The drive may still be reading the disc or another player may be using it.",
            _ when s.UsesAacs && driveInactive=>"Reel opened the title but received no playable stream. Windows reports that AACS is inactive on this drive.",
            _ when s.UsesAacs=>"Reel found an AACS-protected Blu-ray. No playable audio or video arrived. The drive or reader may be unable to unlock this title.",
            _=>"Reel opened the title but received no playable audio or video. Check the selected title and playback support."
        });
        return (current,message);
    }

    internal string Finish(string outcome,PlaybackState state,bool save)
    {
        if (state.ReaderErrorCode is int code && state.StartupHint != null && !HasOutput(state))
            Mark($"AACS reader initialization code={code}");
        Mark($"{outcome}, AACS={state.UsesAacs}, reader hint={state.StartupHint!=null}, bytes={state.InputBytes}, audio={state.DecodedAudio}, video={state.DecodedVideo}, pictures={state.DisplayedPictures}");
        string report;
        lock(events)report=string.Join(Environment.NewLine,events);
        if(save)
        {
            long id=Interlocked.Increment(ref latest);
            _=Task.Run(()=>
            {
                lock(writeLock)if(id==Volatile.Read(ref latest))SaveLatest(report);
            });
        }
        return report;
    }

    // Keep only the most recent attempt. Never store titles, paths, native
    // log text, drive identifiers or playback configuration.
    private static readonly object writeLock=new();
    private static long latest;
    private static void SaveLatest(string report)
    {
        try
        {
            string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if(string.IsNullOrEmpty(local))return;
            var folder=Directory.CreateDirectory(Path.Combine(local,"Reel"));
            if(folder.Attributes.HasFlag(FileAttributes.ReparsePoint))return;
            string path=Path.Combine(folder.FullName,"disc-startup.log");
            if(!File.Exists(path) || !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                File.WriteAllText(path,report);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
    }
}
