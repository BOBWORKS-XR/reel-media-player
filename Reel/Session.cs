using Reel.Optical;
using Reel.Playback;

namespace Reel;

internal sealed partial class MainWindow
{
    private void OpenFiles()
    {
        using var picker=new OpenFileDialog{Title="Open media",Filter=Sources.Filter(false),Multiselect=true,RestoreDirectory=true};
        if(picker.ShowDialog(this)==DialogResult.OK)LoadPaths(picker.FileNames);
    }
    private void OpenFolder()
    {
        using var picker=new FolderBrowserDialog{Description="Choose a media folder, DVD or Blu-ray folder",UseDescriptionForTitle=true,ShowNewFolderButton=false};
        if(picker.ShowDialog(this)==DialogResult.OK)LoadPaths([picker.SelectedPath]);
    }
    private void OpenDisc()
    {
        var roots=Discs.Drives();
        if(roots.Length==1)LoadPaths(roots,roots);
        else ShowMenu(disc.Visible?disc:media,m=>DriveItems(m.Items));
    }
    private void AddSubtitle()
    {
        if(!active)return;
        using var picker=new OpenFileDialog{Title="Add subtitles",Filter=Sources.Filter(true),RestoreDirectory=true};
        if(picker.ShowDialog(this)==DialogResult.OK)player.AddSubtitle(picker.FileName);
    }

    // Cancel stops using a result immediately, but it cannot interrupt a
    // synchronous Windows read. Keep that read visible to retries and export.
    private sealed record DiscRead(string[] Roots,DiscStartup? Attempt,Task Released)
    {
        internal bool IsBusy=>Attempt==null || Attempt.Started;
    }
    private readonly List<DiscRead> reads=[];
    private Action TrackRead(string[] roots,DiscStartup? attempt=null)
    {
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read=new DiscRead(roots,attempt,finished.Task);
        reads.Add(read);
        return ()=>
        {
            reads.Remove(read);
            finished.TrySetResult();
        };
    }
    private bool releasing;
    private Task ReleaseOf(string root) =>
        reads.FirstOrDefault(r=>r.IsBusy &&
            r.Roots.Contains(root,StringComparer.OrdinalIgnoreCase))?.Released ?? player.DriveReleased(root);

    private async void LoadPaths(string[] paths,string[]? drives=null,int startSeconds=0)
    {
        if(closing || paths.Length==0)return;
        var subtitles=paths.Where(Sources.Subtitle).ToArray();
        paths=paths.Except(subtitles).ToArray();
        if(paths.Length==0)
        {
            if(active)foreach(string path in subtitles)player.AddSubtitle(path);
            else Fail("Open a video first, then drop the subtitle file on the player.");
            return;
        }
        EndStartup("Replaced");
        CancelProbe();
        var attempt=startup=new DiscStartup();
        var cts=probe=new CancellationTokenSource();
        var token=cts.Token;
        pendingRoots=paths.Select(p=>Path.GetPathRoot(p)??"").Where(r=>r.Length==3).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        opening=true;active=false;fault=null;current=null;seekTarget=-1;
        items.Clear();index=-1;
        if(player.Snapshot().Status is not ("Stopped" or "Idle"))player.Stop();
        Task release=Task.WhenAll(pendingRoots.Select(ReleaseOf));
        Action? releaseRead=null;
        if(!release.IsCompleted)attempt.Probing(ProbeStep.Release);
        else if(drives!=null)attempt.Probing(ProbeStep.Drive);
        state=new();
        ArtworkState("Opening media…","",Symbol.Play);
        home.Visible=true;
        UpdateState();
        try
        {
            await release.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            releaseRead=TrackRead(pendingRoots,attempt);
            List<Item> result=await Task.Run(()=>Sources.Resolve(paths,token,drives,attempt.Probing),token);
            if(token.IsCancellationRequested || closing)return;
            if(startSeconds>0 && (paths.Length!=1 || result.Count!=1 || result[0].Disc?.Kind==DiscKind.AudioCd ||
                (result[0].Disc==null && !string.Equals(result[0].Path,Path.GetFullPath(paths[0]),StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException(Reel.StartPosition.Usage);
            items.AddRange(result);
            opening=false;pendingRoots=[];
            StartItem(0,attempt,startSeconds);
            foreach(string path in subtitles)player.AddSubtitle(path);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex)
        {
            if(!token.IsCancellationRequested && !closing)
                Fail(ex is IOException or InvalidDataException or UnauthorizedAccessException?ex.Message:
                    "This location could not be opened. Choose an accessible local file, folder or disc.");
        }
        finally
        {
            releaseRead?.Invoke();
            if(ReferenceEquals(probe,cts)){probe=null;pendingRoots=[];}
            cts.Dispose();
        }
    }

    private void CancelProbe(){probe?.Cancel();probe=null;opening=false;pendingRoots=[];}
    private void EndStartup(string result)
    {
        if(startup is {Started:true} attempt)log(attempt.Finish(result,state,saveTiming));
        startup=null;
    }
    private void StartItem(int i,DiscStartup? attempt=null,int startSeconds=0)
    {
        if(i<0||i>=items.Count||closing)return;
        if(startup!=attempt)EndStartup("Replaced");
        index=i;
        current=items[i];active=true;opening=false;selectedDvdTitle=false;
        fault=null;seekTarget=-1;preview=null;
        Text=$"{current.Name} — Reel";
        header.Invalidate();
        if(current.Disc is {} discSource)
        {
            // Only the native title reader takes a per-open configuration.
            if(discSource is {IsPhysical:true,Kind:DiscKind.BluRay,HasProtectionIndicators:true,
               PlaybackServer:false,FreshTitle:false} && database?.ActivePath!=null)
            {
                discSource=discSource with {FreshTitle=true};
                current=current with {Disc=discSource};
            }
            startup=attempt??new DiscStartup();
            startup.Open(discSource);
        }
        else startup=null;
        // Keep the offset local to this open. Queue replay uses the original options.
        string[] options=current.Disc?.Options??[];
        if(startSeconds>0)options=[..options,FormattableString.Invariant($":start-time={startSeconds}")];
        player.Open(current.Disc?.Mrl??current.Path,options,current.OpticalRoot,current.Disc?.FreshTitle==true,startSeconds);
        UpdateState();
    }
    private void Fail(string message)
    {
        EndStartup("Failed");
        Stop();fault=message;
        ArtworkState("Unable to play",message,Symbol.Alert);
        log("Open failed.");
    }

    private void Stop()
    {
        if(closing)return;
        EndStartup("Stopped");
        CancelProbe();player.Stop();active=false;fault=null;
        // Never retain an optical source after Stop. A subsequent open will probe
        // the disc that is actually in the drive, even if a notification was lost.
        if(items.Any(x=>x.OpticalRoot!=null)){items.Clear();index=-1;}
        current=null;seekTarget=-1;preview=null;
        Text="Reel";header.Invalidate();transport.Invalidate();state=new();
        if(fullscreen)ToggleFull();
        ArtworkState();home.Visible=true;
        UpdateState();
    }

    private void PlayPause()
    {
        if(active)player.TogglePause();
        else if(opening)Stop();
        else if(index>=0 && index<items.Count)StartItem(index);
        else OpenFiles();
    }
    private long Position=>seekTarget>=0 && Environment.TickCount64<seekUntil ? seekTarget:state.Time;
    private void Seek(long ms)
    {
        if(!active || !state.Seekable || state.Length<=0)return;
        seekTarget=Math.Clamp(ms,0,Math.Max(0,state.Length-1));seekUntil=Environment.TickCount64+620;
        player.Seek(seekTarget);
    }
    private void Skip(long delta)=>Seek(Position+delta);
    private void Volume(int value)
    {
        volume=Math.Clamp(value,0,100);
        player.SetVolume(volume);
        if(muted && volume>0)ToggleMute();
        gain.Fraction=volume/100d;transport.Invalidate();
    }
    private void ToggleMute()
    {
        muted=!muted;player.SetMute(muted);UpdateState();
    }
    private void Step(int direction)
    {
        if(active && state.Chapters.Count>1)
        {
            // LibVLC updates the clock before the chapter index on a seek. Use the
            // chapter table for that interval when this title provides real offsets.
            int at=state.Chapter;
            // A direct chapter selection does the reverse (index before clock).
            // Only derive an index while a time-based seek is pending.
            if(seekTarget>=0 && state.Chapters.Any(c=>c.Offset>0) && state.Chapters.All(c=>c.Offset>=0))
                at=state.Chapters.LastOrDefault(c=>c.Offset<=seekTarget)?.Id??at;
            int chapter=at+direction;
            if(chapter>=0 && chapter<state.Chapters.Count){SelectChapter(chapter);return;}
        }
        int i=index+direction;
        if(i>=0 && i<items.Count)StartItem(i);
        else if(active && direction<0)Seek(0);
    }
    private void Cycle(IReadOnlyList<Choice> choices,int id,Action<int> change)
    {
        if(!active || choices.Count==0)return;
        var ids=choices.Select(t=>t.Id).ToArray();
        change(ids[(Array.IndexOf(ids,id)+1)%ids.Length]);
    }
    private long Duration(Choice c)=>c.Duration>0 ? c.Duration :
        current?.DvdLengths is {} lengths && c.Id>=0 && c.Id<lengths.Length?lengths[c.Id]:0;
    private void SelectChapter(int id)
    {
        seekTarget=-1;
        player.SelectChapter(id);
    }
    private void SelectTitle(int id)
    {
        selectedDvdTitle=true;seekTarget=-1;player.SelectTitle(id);
    }
    private void UpdateState()
    {
        if(closing || player==null)return;
        if(!active && !opening)
        {
            bool busy=player.ActiveDrive!=null || reads.Any(r=>r.IsBusy);
            if(busy || releasing)
            {
                releasing=busy;
                string detail=busy?"Releasing the drive…":"or drop files anywhere";
                if(fault!=null)ArtworkState("Unable to play",busy?fault+"\n"+detail:fault,Symbol.Alert);
                else ArtworkState("",detail);
            }
        }
        else releasing=false;
        if(opening && startup is {Started:true} && !ShowStartup())return;
        if(active)
        {
            var s=state=player.Snapshot();
            if(seekTarget>=0 && (Environment.TickCount64>=seekUntil ||
                s.Chapters.Any(c=>c.Id==s.Chapter && c.Duration>0 && c.Offset<=seekTarget && seekTarget<c.Offset+c.Duration &&
                                  c.Offset<=s.Time && s.Time<c.Offset+c.Duration)))
                seekTarget=-1;
            if(s.Status=="Error")
            {
                string message=current?.Disc is {} src ? Discs.FailureMessage(src,s.Error)
                    : s.Error??"Cannot open this file. Check its location or media format.";
                Fail(message);return;
            }
            if(s.Status is "Ended" or "Stopped")
            {
                if(s.Status=="Ended" && index+1<items.Count)StartItem(index+1);
                else Stop();
                return;
            }
            if(!selectedDvdTitle && current?.Disc?.Kind==DiscKind.Dvd && s.Titles.Count>1 && s.Status=="Playing")
            {
                var longest=s.Titles.Where(t=>!t.IsMenu).MaxBy(Duration);
                selectedDvdTitle=true;
                if(longest!=null && Duration(longest)>0 && longest.Id!=s.Title)SelectTitle(longest.Id);
            }
            if(startup!=null && startup.HasOutput(s))EndStartup("Playback started");
            if(startup!=null)
            {
                if(!ShowStartup())return;
            }
            else if(s.HasVideo && s.Status is "Playing" or "Paused" or "Buffering")home.Visible=false;
            else if(s.Status is "Playing" or "Paused" && s.DecodedAudio>0 && !s.HasVideo)
            {
                ArtworkState(current?.Name??"Audio",s.Status=="Paused"?"Paused":"Now playing",Symbol.Note);home.Visible=true;
            }
            else if(s.Status=="Opening" || (s.Status=="Buffering" && s.Time==0))
            {
                ArtworkState("Opening media…",current?.Name??"",Symbol.Play);home.Visible=true;
            }
        }

        static void Set(Command c,Symbol glyph,bool selected=false)
        {
            if(c.Glyph==glyph && c.Selected==selected)return;
            c.Glyph=glyph;c.Selected=selected;c.Invalidate();
        }
        Set(play,active && state.Status!="Paused"?Symbol.Pause:Symbol.Play);
        Set(sound,muted||volume==0?Symbol.Muted:Symbol.Sound);
        Set(subs,Symbol.Captions,state.Subtitle>=0 && active);
        Set(full,fullscreen?Symbol.ExitFull:Symbol.Full);
        Set(queue,Symbol.Queue,items.Count>1);
        timeline.Enabled=active && state.Seekable && state.Length>0;
        timeline.Fraction=state.Length>0?Position/(double)state.Length:0;
        if(state.Length>0)timeline.Marks=state.Chapters.Where(c=>c.Offset>0).Select(c=>c.Offset/(double)state.Length).ToArray();
        else timeline.Marks=[];
        back.Enabled=forward.Enabled=timeline.Enabled;
        prev.Enabled=next.Enabled=active&&(state.Chapters.Count>1 || items.Count>1);
        stop.Enabled=active||opening||fault!=null;
        subs.Enabled=audio.Enabled=chapters.Enabled=active;
        full.Enabled=active||fullscreen;
        if(!hidden && active)transport.Invalidate(new Rectangle(0,0,transport.Width,SingleRow?transport.Height:this.U(30)));

        CheckChrome();
    }

    private bool ShowStartup()
    {
        var attempt=startup!;
        long elapsed=attempt.Elapsed;
        var (stage,error)=attempt.Check(elapsed,opening,player.EngineReady,state);
        if(error!=null)
        {
            EndStartup("Timed out");
            Fail(error);
            return false;
        }
        ArtworkState(stage,$"{elapsed/1000} s   ·   Ctrl+S to stop",Symbol.Disc);
        home.Visible=true;
        return true;
    }
}

