// Compiled only with -p:ReelQA=true. No test hooks are exposed in a normal build.
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Reel.Playback;
using Reel.Optical;

namespace Reel;

// Never use a network connection or a real user's database in the window suite.
internal sealed class DatabaseFixture : System.Net.Http.HttpMessageHandler
{
    protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
        System.Net.Http.HttpRequestMessage request,CancellationToken cancel)
    {
        using var data=new MemoryStream();
        using(var zip=new System.IO.Compression.ZipArchive(data,System.IO.Compression.ZipArchiveMode.Create,true))
        using(var text=new StreamWriter(zip.CreateEntry("keydb.cfg").Open()))
            text.WriteLine("0x"+new string('0',40)+" = Generated title | D | 2024-01-01");
        var content=new System.Net.Http.ByteArrayContent(data.ToArray());
        content.Headers.LastModified=DateTimeOffset.UtcNow;
        return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=content});
    }
}

internal static class WindowTest
{
    internal static string Target="";
    private static readonly Stopwatch Watch=Stopwatch.StartNew();
    internal static void Record(string message)
    {
        lock(Watch)File.AppendAllText(Path.Combine(Target,"window.log"),$"{Watch.Elapsed.TotalSeconds,7:0.000}  {message}\n");
    }
    [STAThread]private static int Main(string[] args)
    {
        Target=args[1];
        Directory.CreateDirectory(Target);
        int result=1;
        try
        {
            ApplicationConfiguration.Initialize();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            using var fake=new DatabaseFixture();
            var db=new DiscDatabase(Path.Combine(Target,"Reel QA – 字幕"),fake);
            using var w=new MainWindow([],Record,db);
            w.Shown+=(_,_)=>w.BeginInvoke(async ()=>{
                try {await w.RunTest(args[0],args[2]);result=0;}
                catch(Exception e){Record("FAIL "+e);}
                finally{w.Close();}
            });
            Application.Run(w);
            Record($"Exited with {result}");
            return result;
        }
        catch(Exception ex){Record("FATAL "+ex);return 2;}
    }
}

internal sealed partial class MainWindow
{
    private static void Record(string line)=>WindowTest.Record(line);
    [DllImport("user32.dll")]private static extern bool PrintWindow(nint hwnd,nint hdc,uint flags);
    [StructLayout(LayoutKind.Sequential)]
    private struct ListInfo
    {
        internal int Size;
        internal Rectangle Item,Button;
        internal int State;
        internal nint Combo,Edit,List;
    }
    [DllImport("user32.dll")]private static extern bool GetComboBoxInfo(nint hwnd,ref ListInfo info);
    [DllImport("user32.dll")]private static extern bool GetClientRect(nint hwnd,out Rectangle rect);
    private async Task CheckExportColors(ComboBox box,string name)
    {
        static Bitmap Capture(nint handle,bool popup=false)
        {
            if(!GetClientRect(handle,out var rect) || rect.Width<=0 || rect.Height<=0)throw new Exception("Missing list rectangle");
            var image=new Bitmap(rect.Width,rect.Height);
            using var g=Graphics.FromImage(image);
            var dc=g.GetHdc();
            try
            {
                // PrintWindow can capture a partly painted popup on a private desktop.
                // Ask the native list to render all its client rows directly to this DC.
                const int WM_PRINTCLIENT=0x0318, PRF_CLIENT=4, PRF_ERASEBKGND=8;
                if(popup)SendMessage(handle,WM_PRINTCLIENT,dc,PRF_CLIENT|PRF_ERASEBKGND);
                else if(!PrintWindow(handle,dc,3))throw new Exception("Export choices capture failed");
            }
            finally { g.ReleaseHdc(dc); }
            return image;
        }
        bool IsUi(Color color)=>new[]{Ui.Hover,Ui.Edge,Ui.Bar}.Contains(color);
        using var field=Capture(box.Handle);
        field.Save(Path.Combine(WindowTest.Target,name+"-field.png"));
        box.Focus();
        box.DroppedDown=true;
        try
        {
            await Until(()=>box.DroppedDown,name+" opened");
            var info=new ListInfo{Size=Marshal.SizeOf<ListInfo>()};
            if(!GetComboBoxInfo(box.Handle,ref info))throw new Exception("Missing export choices");
            using var list=Capture(info.List,popup:true);
            list.Save(Path.Combine(WindowTest.Target,name+"-list.png"));
            Check(IsUi(field.GetPixel(field.Width-box.U(50),field.Height/2)),name+" has a dark field");
            Check(IsUi(field.GetPixel(field.Width-box.U(5),field.Height/2)) &&
                field.GetPixel(0,0).ToArgb()!=Color.White.ToArgb(),name+" has a dark arrow area and frame");
            Check(Enumerable.Range(0,box.Items.Count).All(i=>IsUi(list.GetPixel(list.Width-box.U(50),
                i*box.ItemHeight+box.ItemHeight/2))),name+" has dark list rows");
            for(int i=0;i<box.Items.Count;i++)
            {
                int lit=0;
                for(int y=i*box.ItemHeight;y<(i+1)*box.ItemHeight;y++)
                    for(int x=box.U(8);x<list.Width-box.U(20);x++)
                        if(list.GetPixel(x,y).GetBrightness()>0.65f)lit++;
                Check(lit>15,name+" shows text in row "+i);
            }
        }
        finally {box.DroppedDown=false;}
        if(box.Items.Count>1)
        {
            box.SelectedIndex=1;
            box.Update();
            using var changed=Capture(box.Handle);
            changed.Save(Path.Combine(WindowTest.Target,name+"-selected.png"));
            Check(box.SelectedItem?.ToString()?.Contains("MP4")==true &&
                IsUi(changed.GetPixel(changed.Width-box.U(40),changed.Height/2)),name+" selection stays dark");
            box.SelectedIndex=0;
        }
    }
    private void CaptureApp(string name)
    {
        using var bitmap=new Bitmap(Width,Height);
        DrawToBitmap(bitmap,new Rectangle(0,0,Width,Height));
        bitmap.Save(Path.Combine(WindowTest.Target,name+".png"));
        Record($"Under center = {GetChildAtPoint(new Point(Width/2,Height/2))?.GetType().Name}, home idx={Controls.GetChildIndex(home)}, video idx={Controls.GetChildIndex(video)}");
        using var native=new Bitmap(Width,Height);
        using(var g=Graphics.FromImage(native))
        {
            nint dc=g.GetHdc();bool ok=PrintWindow(Handle,dc,2);g.ReleaseHdc(dc);
            Record("PrintWindow "+ok);
        }
        native.Save(Path.Combine(WindowTest.Target,name+"-native.png"));
        if(home.Visible)
        {
            using var art=new Bitmap(home.Width,home.Height);
            home.DrawToBitmap(art,home.ClientRectangle);art.Save(Path.Combine(WindowTest.Target,name+"-canvas.png"));
        }
    }
    private static void Check(bool success,string test)
    {
        if(!success)throw new Exception(test);
        Record("PASS "+test);
    }
    private async Task Until(Func<bool> ok,string label,int ms=12000)
    {
        var clock=Stopwatch.StartNew();
        while(!ok())
        {
            if(clock.ElapsedMilliseconds>ms)throw new Exception($"{label} timed out. status={state.Status} t={state.Time} pic={state.DisplayedPictures} ch={state.Chapter} fault={fault}");
            await Task.Delay(45);
        }
        Record($"PASS {label} {state.Status} time={state.Time}, frames={state.DisplayedPictures}, chapter={state.Chapter}");
    }
    private void Key(Keys key)
    {
        var msg=Message.Create(Handle,0x100,(nint)key,0);
        if(!ProcessCmdKey(ref msg,key))throw new Exception("Unhandled "+key);
    }
    internal async Task RunTest(string fixture,string mode)
    {
        Record($"Window at {Bounds} client={ClientSize} dpi={DeviceDpi}");
        await Task.Delay(250);
        Check(home.Visible && disc.Visible && files.Visible && folder.Visible,"home offers all three open actions");
        Check(AllowDrop,"drag and drop registered");
        CaptureApp("home");
        Record("Optical letters: "+string.Join(",",Discs.Drives()));
        if(mode=="home")return;
        if(mode=="all")
        {
            CheckDiscStartup();
            await CheckDatabaseDialog();
        }
        await Functional(fixture,mode);
    }
    private async Task CheckDatabaseDialog()
    {
        static Button ButtonNamed(Form window,string name)=>window.Controls.OfType<Button>().Single(b=>b.Text==name);
        static void SavePicture(Form w,string name)
        {
            using var image=new Bitmap(w.Width,w.Height);
            using var g=Graphics.FromImage(image);
            var hdc=g.GetHdc();
            try{if(!PrintWindow(w.Handle,hdc,2))throw new Exception("Dialog capture failed");}
            finally{g.ReleaseHdc(hdc);}
            image.Save(Path.Combine(WindowTest.Target,name+".png"));
        }
        using(var setup=new DatabaseWindow(database!,true))
        {
            setup.Show(this);
            var options=setup.Controls.OfType<CheckBox>().OrderBy(c=>c.TabIndex).ToArray();
            var submit=ButtonNamed(setup,"Download database");
            Check(!options[0].Checked && options[1].Checked && !submit.Enabled &&
                database!.Choice==DatabaseChoice.Undecided,"opt-in required even with automatic updates selected");
            submit.PerformClick();
            Check(database!.ActivePath==null,"disabled button cannot start a download");
            options[1].Checked=false;
            options[0].Checked=true;
            Check(submit.Enabled && !options[1].Checked,"consent respects manual update choice");
            SavePicture(setup,"database-consent");
            submit.PerformClick();
            await Until(()=>setup.DialogResult==DialogResult.OK,"generated database installed",5000);
            Check(database.Choice==DatabaseChoice.Manual && database.ActivePath!=null,"manual database ready");
            setup.Close();
        }
        using var settings=new DatabaseWindow(database!,false);
        settings.Show(this);
        Check(ButtonNamed(settings,"Check now").Enabled,"accepted user can check now");
        SavePicture(settings,"database-settings");
        ButtonNamed(settings,"Disable database").PerformClick();
        Check(database!.Choice==DatabaseChoice.Skipped && database.ActivePath==null,"disable restores ordinary playback");
    }

    private void CheckDiscStartup()
    {
        var probe=new DiscStartup();
        probe.Probing(ProbeStep.Index);
        Check(probe.Check(14999,true,true,new()).failure==null &&
            probe.Check(15000,true,true,new()).failure?.Contains("index")==true,"timeout identifies the pending Windows disc operation");
        var source=new DiscSource("private-root",DiscKind.BluRay,"private-title","private-path",[],true,null);
        var playerState=new PlaybackState{Status="Playing",Titles=[new Choice(0,"private-title")],
            AudioTracks=[new Choice(-1,"Off")],UsesAacs=true};
        DiscStartup Open()
        {
            var attempt=new DiscStartup();
            attempt.Open(source);
            attempt.Check(500,false,true,playerState);
            return attempt;
        }
        var waiting=Open();
        Check(!waiting.HasOutput(playerState) && waiting.Check(8499,false,true,playerState).failure==null &&
            waiting.Check(8500,false,true,playerState).failure?.Contains("AACS")==true,
            "Playing with a title and an Off entry is not playable media");
        Check(Open().Check(8500,false,true,playerState with {DecodedVideo=1,DecodedAudio=1}).failure?.Contains("AACS")==true,
            "a stream header alone cannot extend the no-stream deadline");
        Check(waiting.Check(8500,false,true,playerState with {StartupHint="Specific error"}).failure=="Specific error",
            "reader error takes precedence over a generic timeout");
        Check(!waiting.Finish("Timed out",playerState,false).Contains("private-"),"disc timing omits paths and titles");
        var paused=Open();
        paused.Check(5000,false,true,playerState with {Status="Paused"});
        Check(paused.Check(30000,false,true,playerState with {Status="Paused"}).failure==null &&
            paused.Check(30001,false,true,playerState).failure==null &&
            paused.Check(33500,false,true,playerState).failure==null && paused.Check(33501,false,true,playerState).failure!=null,
            "a pause before the first frame preserves both startup deadlines");
        var tracks=Open();
        var video=playerState with {HasVideo=true};
        Check(tracks.Check(8500,false,true,video).failure==null &&
            tracks.Check(25000,false,true,video).failure?.Contains("decoder")==true,"tracks without output have a decoder deadline");
        Check(!tracks.HasOutput(video with {DecodedVideo=1,DecodedAudio=1}) &&
            tracks.HasOutput(video with {DisplayedPictures=1}) &&
            tracks.HasOutput(new PlaybackState{DecodedAudio=2,Time=50}),"startup accepts actual picture or advancing audio");
        Check(Player.BluRayDiagnostic("Disc is using AACS")==null &&
            Player.BluRayDiagnostic("This disc seems to be encrypted")?.Contains("encrypted")==true &&
            Player.BluRayDiagnostic("AACS MMC failed")?.Contains("communication")==true,
            "AACS detection alone is not an error");

        Check(Discs.FailureMessage(source,new NativeTitles.AacsStatus(true,true,false,-2).Hint(false)).Contains("configuration") &&
            Discs.FailureMessage(source,new NativeTitles.AacsStatus(true,true,false,-10).Hint(false)).Contains("does not support"),
            "stock reader distinguishes missing configuration from unsupported AACS version");
        Check(default(NativeTitles.AacsStatus).Hint(false)==null &&
            new NativeTitles.AacsStatus(true,true,true,-2).Hint(false)==null &&
            new NativeTitles.AacsStatus(true,true,false,-10).Hint(true)?.Contains("does not support")==false,
            "clear, handled and optional server titles avoid false stock reader diagnoses");
        var advisory=new DiscStartup();
        var noTitle=new DiscStartup();
        noTitle.Open(source with {DriveAacsCurrent=false,PlaybackServer=true,FreshTitle=true});
        var noTitleResult=noTitle.Check(25000,false,true,new PlaybackState{Status="Opening",UsesAacs=true});
        Check(noTitleResult.stage.Contains("MakeMKV") && noTitleResult.failure?.Contains("did not return")==true,
            "server timeout before title discovery does not claim the title opened");
        advisory.Open(source with {DriveAacsCurrent=false});
        Check(advisory.Check(0,false,true,playerState).failure==null &&
            advisory.HasOutput(playerState with {DisplayedPictures=1}),
            "an inactive drive feature cannot reject a playable title");
        Check(advisory.Check(8000,false,true,playerState).failure?.Contains("inactive")==true &&
            advisory.Check(8000,false,true,playerState with {StartupHint="Specific error"}).failure=="Specific error",
            "only a stalled AACS title reports the advisory when no better error exists");
        Check(Reel.StartPosition.TryParse(["--start-at=00:12:34","film.mkv"],out var targets,out int seconds,out _)
            && seconds==754 && targets.SequenceEqual(["film.mkv"]),"explicit single-input start time");
        Check(!Reel.StartPosition.TryParse(["--start-at=04:60:00","film.mkv"],out _,out _,out _) &&
            !Reel.StartPosition.TryParse(["--start-at=00:12:34","a","b"],out _,out _,out _),"reject invalid times and playlist-wide resume");
        Check(Reel.StartPosition.TryParse(["--volume=50","--start-at=00:12:54","film.mkv"],out targets,out seconds,out var gain)
            && seconds==774 && gain==50 && targets.SequenceEqual(["film.mkv"]),"explicit player volume alongside start time");
        Check(!Reel.StartPosition.TryParse(["--volume=101"],out _,out _,out _) &&
            !Reel.StartPosition.TryParse(["--volume=50","--volume=25"],out _,out _,out _),"reject invalid or duplicate volume");
        bool called=false;
        foreach(var skip in new[]{source,source with {IsPhysical=false,HasProtectionIndicators=true},
            source with {Kind=DiscKind.Dvd,HasProtectionIndicators=true}})
            TitleAccess.Check(skip,_=>called=true,CancellationToken.None);
        Check(!called,"skip drive feature checks on folders, DVDs and unmarked discs");

        startup=probe;opening=true;
        UpdateState();
        Check(home.Visible && home.Title.Contains("index") && home.Detail.Contains("Ctrl+S"),"pending stage and stop shortcut visible");
        CaptureApp("pending-index");
        Key(Keys.Control|Keys.S);
        Check(startup==null && !opening && disc.Visible,"stop clears pending startup");
        Fail(waiting.Check(8500,false,true,playerState).failure!);
        Check(home.Visible && dismiss.Visible && home.Detail.Contains("AACS"),"timed out disc reports protection issue on the player");
        CaptureApp("protected-timeout");
        Key(Keys.Escape);
    }
    [DllImport("user32.dll")]private static extern bool PostMessage(nint hwnd,uint message,nint w,nint l);
    public override bool PreProcessMessage(ref Message msg)
    {
        bool modified=ModifierKeys!=Keys.None;
        bool handled=base.PreProcessMessage(ref msg);
        if(msg.Msg==0x100 && msg.WParam==(nint)Keys.Space)
            Record($"QA Space modified={modified} handled={handled} popup={popup?.Visible==true} active={active} pausable={state.Pausable}");
        return handled;
    }
    private void Press(Keys key)
    {
        if(!PostMessage(Handle,0x100,(nint)key,1) || !PostMessage(Handle,0x101,(nint)key,0))
            throw new Exception($"Failed to post {key} to the test window.");
    }
    private void Drop(string[] paths)
    {
        var obj=new DataObject(DataFormats.FileDrop,paths);
        var evt=new DragEventArgs(obj,0,20,20,DragDropEffects.Copy,DragDropEffects.None);
        OnDragEnter(evt);
        Check(evt.Effect==DragDropEffects.Copy,"file drop accepted");
        OnDragDrop(evt);
    }
    private Task DecodeFrame(string filename)
    {
        // Capture the actual video surface through DWM. Native snapshot requests
        // change the on-screen picture in VLC 3, so avoid them in pause tests.
        using var img=new Bitmap(Width,Height);
        using(var g=Graphics.FromImage(img))
        {
            nint dc=g.GetHdc();bool ok=PrintWindow(Handle,dc,2);g.ReleaseHdc(dc);
            Check(ok,"capture displayed video "+filename);
        }
        using var center=img.Clone(Rectangle.Inflate(video.Bounds,-120,-50),img.PixelFormat);
        center.Save(Path.Combine(WindowTest.Target,filename+".png"));
        return Task.CompletedTask;
    }
    private void MenuPicture(string file)
    {
        using var img=new Bitmap(popup!.Width,popup.Height);
        popup.DrawToBitmap(img,new Rectangle(Point.Empty,img.Size));
        img.Save(Path.Combine(WindowTest.Target,file+".png"));
    }
    [DllImport("user32.dll")]private static extern nint GetWindowDC(nint hwnd);
    [DllImport("user32.dll")]private static extern int ReleaseDC(nint hwnd,nint hdc);
    [DllImport("gdi32.dll")]private static extern uint GetPixel(nint dc,int x,int y);
    private int framePaints,activationPaints;
    protected override void DefWndProc(ref Message m)
    {
        if(m.Msg==0x85)framePaints++;
        if(m.Msg==0x86 && m.LParam!=-1)activationPaints++;
        base.DefWndProc(ref m);
    }
    private void ProbeFrame(string label)
    {
        uint[] Edges(string phase)
        {
            nint dc=GetWindowDC(Handle);
            try
            {
                string EdgeColor(int x,int y)=>GetPixel(dc,x,y).ToString("X6");
                Record($"{label} {phase} BGR top={EdgeColor(Width/2,2)} right={EdgeColor(Width-3,Height/2)} lower={EdgeColor(Width/2-100,Height-3)} left={EdgeColor(2,Height/2)}");
                return [GetPixel(dc,Width/2,2),GetPixel(dc,Width-3,Height/2),GetPixel(dc,Width/2-100,Height-3),GetPixel(dc,2,Height/2)];
            }
            finally{ReleaseDC(Handle,dc);}
        }
        Refresh();
        var before=Edges("before");
        framePaints=activationPaints=0;
        nint deactivated=SendMessage(Handle,0x86,0,0);
        var inactive=Edges("inactive");
        SendMessage(Handle,0x86,1,0);
        var activated=Edges("active");
        SendMessage(Handle,0x85,1,0);
        var paint=Edges("paint");
        Record($"{label} default frame paints={framePaints} activation paints={activationPaints} deactivation result={deactivated}");
        Check(deactivated!=0 && framePaints==0 && activationPaints==0,label+" accepts deactivation without default frame painting");
        Check(!before.Contains(0xffffffffu) && before.SequenceEqual(inactive) && before.SequenceEqual(activated) && before.SequenceEqual(paint),
            label+" four edge pixels unchanged on focus loss, return and repaint");
    }
    private void CheckMenuRows(ToolStripDropDown menu,string name)
    {
        using var img=new Bitmap(menu.Width,menu.Height);
        menu.DrawToBitmap(img,new Rectangle(Point.Empty,img.Size));
        img.Save(Path.Combine(WindowTest.Target,name+".png"));
        var offsets=new List<double>();
        void Measure(Rectangle row,int left,int right)
        {
            int top=row.Bottom,last=row.Top;
            for(int y=row.Top;y<row.Bottom;y++)
            for(int x=left;x<right;x++)
            {
                var pixel=img.GetPixel(x,y);
                if(pixel.R<100 || pixel.G<100 || pixel.B<100)continue;
                top=Math.Min(top,y);last=Math.Max(last,y);
            }
            if(top>last)throw new Exception("No menu text in "+name);
            offsets.Add((top+last+1-row.Top-row.Bottom)/2.0);
        }
        foreach(var item in menu.Items.OfType<ToolStripMenuItem>().Where(i=>i.Visible))
        {
            var row=item.Bounds;
            if(item.Checked)
            {
                int top=row.Bottom,last=row.Top;
                for(int y=row.Top;y<row.Bottom;y++)
                for(int x=row.Left;x<row.Left+this.U(32);x++)
                {
                    var color=img.GetPixel(x,y);
                    if(color.R<190 || color.G>180 || color.B>145)continue;
                    top=Math.Min(top,y);last=Math.Max(last,y);
                }
                Check(top<=last && Math.Abs(top+last+1-row.Top-row.Bottom)<=2,name+" selection dot centered");
            }
            // Measure the label and shortcut independently for the first two-column row.
            if(offsets.Count==0 && !string.IsNullOrEmpty(item.ShortcutKeyDisplayString))
            {
                Measure(row,row.Left+this.U(33),row.Left+row.Width/2);
                Measure(row,row.Left+row.Width/2,row.Right-this.U(22));
            }
            else Measure(row,row.Left+this.U(33),row.Right-this.U(22));
        }
        Record($"{name} glyph centers relative to row centers (px) {string.Join(", ",offsets)}");
        // The visible glyphs differ by ascenders and descenders even on the same baseline.
        Check(offsets.Count!=0 && offsets.All(v=>Math.Abs(v)<=this.U(2)),name+" menu text centered");
    }
    private async Task Functional(string fixture,string mode)
    {
        string FileAt(string name)=>Path.Combine(fixture,name);
        bool VisibleVideo()=>active && state.Status=="Playing" && state.DisplayedPictures>5 && !home.Visible;
        if(!Directory.Exists(fixture) || !File.Exists(FileAt("Chapters.mkv")))throw new FileNotFoundException("Generate the media fixtures first.");
        if(mode=="menus")
        {
            MediaMenu();await Task.Delay(80);CheckMenuRows(popup!,"media");popup!.Close();
            Shortcuts();await Task.Delay(80);CheckMenuRows(popup!,"shortcuts");popup!.Close();
            player.SetMute(true);muted=true;
            LoadPaths([FileAt("Chapters.mkv")]);
            await Until(VisibleVideo,"moving generated video",20000);
            BeginInvoke(()=>Key(Keys.Control|Keys.E));
            await Until(()=>exportWindow?.Visible==true,"Ctrl+E opens export");
            try
            {
                var form=exportWindow!;
                var lists=form.Controls.OfType<ComboBox>().ToArray();
                await Until(()=>lists.Length==2 && lists.All(b=>b.SelectedIndex>=0),"file export choices ready");
                Check(lists.Any(b=>b.Items.Count==2 && b.SelectedItem!.ToString()!.Contains("MKV")),"MKV and MP4 choices");
                using var capture=new Bitmap(form.ClientSize.Width,form.ClientSize.Height);
                using var canvas=Graphics.FromImage(capture);
                var dc=canvas.GetHdc();bool ok=PrintWindow(form.Handle,dc,3);canvas.ReleaseHdc(dc);
                Check(ok,"export dialog captured");
                capture.Save(Path.Combine(WindowTest.Target,"export.png"));
            }
            finally{exportWindow?.Close();}
            await Until(()=>exportWindow==null,"close export");
            PlaybackMenu();await Task.Delay(80);CheckMenuRows(popup!,"playback");popup!.Close();
            TracksMenu();await Task.Delay(80);CheckMenuRows(popup!,"tracks");
            var audioItem=(ToolStripMenuItem)popup!.Items[0];
            audioItem.ShowDropDown();await Task.Delay(80);
            CheckMenuRows(audioItem.DropDown,"audio-submenu");
            audioItem.HideDropDown();popup!.Close();
            Key(Keys.F);ChapterMenu();await Task.Delay(80);CheckMenuRows(popup!,"chapters");popup!.Close();
            Key(Keys.Escape);
            LoadPaths([FileAt("BluRay")]);
            await Until(()=>VisibleVideo() && current?.Disc?.Kind==DiscKind.BluRay,"generated Blu-ray playback",25000);
            BeginInvoke(()=>Key(Keys.Control|Keys.E));
            await Until(()=>exportWindow?.Visible==true,"disc export opens");
            try
            {
                var choices=exportWindow!.Controls.OfType<ComboBox>().ToArray();
                await Until(()=>choices.Any(c=>c.Items.Count==6),"two standard and four 3D options");
                Check(choices.Any(b=>b.SelectedItem?.ToString()?.Contains("00000.mpls")==true),"playlist name mapped to source");
                Check(choices.Any(b=>b.SelectedItem?.ToString() is string t && t.Contains("0:03:12") && t.Contains("4 chapters")),
                    "playlist duration and chapter count shown");
                using var preview=new Bitmap(exportWindow.Width,exportWindow.Height);
                exportWindow.DrawToBitmap(preview,new Rectangle(Point.Empty,exportWindow.Size));
                preview.Save(Path.Combine(WindowTest.Target,"disc-export.png"));
                foreach(var choice in choices)
                    await CheckExportColors(choice,choice.Items.Count==6?"format":"title");
            }
            finally{exportWindow?.Close();}
            await Until(()=>exportWindow==null,"close disc export");
            return;
        }
        if(mode=="chrome")
        {
            player.SetMute(true);muted=true;
            LoadPaths([FileAt("Chapters.mkv")]);
            await Until(VisibleVideo,"moving generated video",20000);
            ProbeFrame("normal");
            var normal=Bounds;
            Check(Edge(new(0,0))==13 && Edge(new(Width-1,Height-1))==17,"normal window keeps resize corners");
            Key(Keys.F);
            bool Bare()=>hidden && !header.Visible && !transport.Visible && video.Bounds==ClientRectangle;
            bool Bar()=>!hidden && !header.Visible && transport.Visible && video.Bounds==ClientRectangle;
            Check(Bare() && Bounds==Screen.FromControl(this).Bounds,"fullscreen enters with only the picture");
            await Task.Delay(280);
            ProbeFrame("fullscreen");
            CaptureApp("fullscreen");
            var bar=PointToScreen(new Point(Width/2,transport.Top+transport.Height/2));
            var center=PointToScreen(new Point(Width/2,Height/2));
            long now=Environment.TickCount64;
            CheckChrome(center,now);
            CheckChrome(PointToScreen(new Point(Width/2,1)),now);
            Check(Bare(),"picture and top movements do not reveal controls");
            CheckChrome(new Point(Bounds.Right+40,bar.Y),now);
            Check(Bare(),"off-monitor movement ignored");
            if(SingleRow)
            {
                CheckChrome(new Point(Bounds.Left+1,Bounds.Bottom-2),now);
                Check(Bare(),"motion beside the bottom bar stays hidden");
            }
            CheckChrome(new Point(bar.X,Bounds.Bottom-1),now);
            Check(Bar(),"bottom center reveals only the transport");
            CheckChrome(bar,now);
            Check(Bar() && transport.Bottom<=Height && transport.Top>=Height-this.U(102),"hover within bar remains visible");
            Check(!SingleRow || (transport.Height==this.U(58) && transport.Width<=this.U(1120)),"compact height and width");
            Record($"monitor={Bounds} bar={transport.Bounds} video={video.Bounds}");
            var buttons=transport.Controls.Cast<Control>().ToArray();
            Check(buttons.All(b=>b.Visible && transport.ClientRectangle.Contains(b.Bounds) &&
                !buttons.Any(other=>other!=b && other.Bounds.IntersectsWith(b.Bounds))),"all controls fit and are separate");
            CaptureApp("hover");
            CheckChrome(center,now);
            Check(Bare(),"leave bar hides it immediately");
            using(var other=new Form{StartPosition=FormStartPosition.Manual,Bounds=new Rectangle(bar.X-160,bar.Y-80,280,140)})
            {
                other.Show();other.Activate();await Task.Delay(130);
                Check(other.Bounds.Contains(bar) && !OverPlayer(bar),"another window covers the same point");
                CheckChrome(bar,Environment.TickCount64);
                Check(Bare(),"hidden behind another app");
            }
            Activate();await Task.Delay(100);
            ProbeFrame("focus-return");
            Key(Keys.Space);await Until(()=>state.Status=="Paused","pause full screen");
            now=Environment.TickCount64;
            CheckChrome(center,now);CheckChrome(bar,now);
            Check(Bar(),"hover during pause");
            transport.Refresh();
            CheckChrome(bar,now+2300);
            Check(Bare(),"idle hides bar during pause");
            CaptureApp("paused-hidden");
            CheckChrome(new Point(bar.X+3,bar.Y),now+2400);
            Check(Bar(),"movement on controls wakes them");
            SendMessage(timeline.Handle,0x201,1,(nint)(timeline.Width/3 + (10<<16)));
            CheckChrome(center,now+2500);
            Check(timeline.Dragging && Bar(),"scrubbing outside bar keeps controls");
            SendMessage(timeline.Handle,0x202,0,(nint)(timeline.Width/3 + (10<<16)));
            CheckChrome(center,now+2600);
            Check(Bare(),"ending scrub outside hides controls");
            await Until(()=>state.Time>25000 && state.Time<35000,"scrub seeks paused video");
            CheckChrome(bar,Environment.TickCount64);
            SendMessage(gain.Handle,0x201,1,(nint)(gain.Width/2 + (10<<16)));
            CheckChrome(center,Environment.TickCount64);
            Check(gain.Dragging && Bar(),"volume drag outside bar keeps controls");
            SendMessage(gain.Handle,0x202,0,(nint)(gain.Width/2 + (10<<16)));
            CheckChrome(center,Environment.TickCount64);
            Check(Bare(),"ending volume drag outside hides controls");
            Key(Keys.F1);
            Check(popup?.Visible==true && Bare(),"shortcut menu works with hidden header");
            popup!.Close();
            CheckChrome(bar,Environment.TickCount64);
            Key(Keys.C);
            CheckChrome(center,Environment.TickCount64);
            Check(popup?.Visible==true && Bar(),"chapter popup keeps bottom bar accessible");
            popup!.Close();
            Key(Keys.Escape);
            await Task.Delay(150);
            ProbeFrame("restored");
            Check(!fullscreen && header.Visible && transport.Visible && normal==Bounds && transport.Region==null,"window restored");
            CaptureApp("windowed");
            ToggleMax();
            await Task.Delay(100);
            Check(WindowState==FormWindowState.Maximized,"maximize");
            Key(Keys.F11);Check(Bare(),"F11 from maximized");
            Key(Keys.Escape);
            Check(WindowState==FormWindowState.Maximized && header.Visible && transport.Visible,"Escape restores maximized window");
            ToggleMax();
            Key(Keys.F);
            Key(Keys.Control|Keys.S);
            await Until(()=>player.Snapshot().Status=="Stopped" && !fullscreen && header.Visible && transport.Visible,"stop restores controls");
            return;
        }
        if(mode is "all" or "swaps")
        {
            string fake=@"Z:\";
            void Change(bool removed)
            {
                nint volume=Marshal.AllocHGlobal(20);
                try
                {
                    Marshal.WriteInt32(volume,0,20);Marshal.WriteInt32(volume,4,2);
                    Marshal.WriteInt32(volume,8,0);Marshal.WriteInt32(volume,12,1<<25);
                    Marshal.WriteInt16(volume,16,1);
                    SendMessage(Handle,0x219,removed?0x8004:0x8000,volume);
                }
                finally{Marshal.FreeHGlobal(volume);}
            }
            // Drive letters below are only attached to in-memory items backed by the local fixture.
            var pending=new DiscStartup();
            pending.Probing(ProbeStep.Index);
            var localRoot=Path.GetPathRoot(FileAt("Sample.mp4"))!;
            var finishRead=TrackRead([localRoot],pending);
            UpdateState();
            Check(home.Detail.Contains("Releasing") && !ReleaseOf(localRoot).IsCompleted && ReleaseOf(fake).IsCompleted,
                "pending Windows read keeps only its own drive busy");
            LoadPaths([FileAt("Sample.mp4")]);
            Check(opening && home.Title.Contains("previous disc read"),"retry waits for the previous read");
            Key(Keys.Control|Keys.S);
            finishRead();
            await Task.Yield();
            Check(!opening && !active && ReleaseOf(localRoot).IsCompleted,"cancelled retry stays cancelled after release");
            var finishScan=BeginExportScan(fake);
            Check(!ReleaseOf(fake).IsCompleted,"export catalog keeps drive busy independently of its dialog");
            try {BeginExportScan(fake);throw new Exception("second scan accepted while drive busy");}
            catch(IOException){Record("PASS second export scan waits for release");}
            finishScan();
            Check(ReleaseOf(fake).IsCompleted,"catalog completion allows playback");
            items.Add(new Item(FileAt("Sample.mp4"),"Simulated disc"){OpticalRoot=fake});
            StartItem(0);
            await Until(()=>VisibleVideo(),"swap baseline",20000);
            var released=ReleaseOf(fake);
            Check(!released.IsCompleted,"native reader owns the simulated drive during playback");
            items[index]=current=current! with { OpticalRoot=null };
            items.Add(new Item(FileAt("Sample.mp4"),"Simulated disc"){OpticalRoot=fake});
            Change(true);
            Check(active && items.Count==1 && items[0].OpticalRoot==null,"remove stale disc from queue while local file continues");
            items[index]=current=current! with { OpticalRoot=fake };
            Change(true);
            await Until(()=>!active && player.Snapshot().Status=="Stopped" && items.Count==0,"simulated active disc removal releases media");
            Check(released.IsCompleted && player.ActiveDrive==null,"native stop releases the drive for export and replay");
            Change(false);await Task.Delay(180);
            Check(!active && items.Count==0,"arrival does not auto-play a disc");
            // Use only the generated local control in the fixture tree.
            string source=Path.GetFullPath(FileAt("UHD-BD"));
            if(new DriveInfo(source).DriveType!=DriveType.Fixed)throw new IOException("Local synthetic fixtures only.");
            if(File.Exists(Path.Combine(AppContext.BaseDirectory,"Reel.TitleReader.dll")))
            {
                await Task.Run(()=>
                {
                    using var input=new DiscInput(Record);
                    Check(input.Load(source,()=>false),"verified native reader opens generated UHD title");
                    Check(!input.Protection.Detected && input.ReaderHint==null,"generated UHD title has no AACS failure");
                    Check(input.Duration==192000 && input.Chapters.Length==4,"native UHD title timing");
                    Check(DiscIo.Install(source)==null,"busy reader prevents conflicting file callbacks");
                    Check(input.PositionAt(48000) && Math.Abs(input.Offset-48000)<1000,"native UHD time seek");
                    Check(input.CanSeek && input.Open(out _),"direct stream supports paced, pausable input");
                    nint block=Marshal.AllocHGlobal(6144);
                    try
                    {
                        Check(input.Read(block,6144)==6144 && DiscIo.Reads>0 && DiscIo.Failures==0,
                            "unbuffered title playback reads one complete unit");
                        byte[] reference=new byte[6144],sample=new byte[768];
                        Marshal.Copy(block,reference,0,reference.Length);
                        foreach(int at in new[]{0,3037,1,3072,0})
                        {
                            Check(input.Seek((ulong)at) && input.Read(block,768)==768,"relative byte seek after native time seek");
                            Marshal.Copy(block,sample,0,sample.Length);
                            Check(reference.AsSpan(at,sample.Length).SequenceEqual(sample),"relative seek returns the exact requested bytes");
                        }
                        Check(!input.Seek(ulong.MaxValue),"out of range byte seek rejected");
                        input.Interrupt();
                        Check(input.Read(block,6144)==0,"stop interrupts title input");
                    }
                    finally {Marshal.FreeHGlobal(block);}
                });
                Check(DiscIo.Closed==DiscIo.Opened && DiscIo.Closed>0,"all direct title handles closed");
            }
            string testDir=Path.Combine(WindowTest.Target,"UHD control");
            string marker=Directory.CreateDirectory(Path.Combine(testDir,"AACS")).FullName;
            foreach(string path in Directory.EnumerateFiles(Path.Combine(source,"BDMV"),"*",SearchOption.AllDirectories))
            {
                string target=Path.Combine(testDir,Path.GetRelativePath(source,path));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(path,target);
            }
            LoadPaths([testDir]);
            await Until(()=>VisibleVideo(),"empty AACS directory permits clear 4K playback");
            long first=state.DisplayedPictures;
            await Until(()=>state.DisplayedPictures>first+6,"clear 4K frames advance");
            Key(Keys.Control|Keys.S);
            await Until(()=>player.Snapshot().Status=="Stopped","clear 4K released");
            // Zero-byte synthetic marker. No disc data or cryptographic material.
            File.WriteAllBytes(Path.Combine(marker,"Unit_Key_RO.inf"),[]);
            LoadPaths([testDir]);
            await Until(()=>fault!=null && !active,"engine rejects deliberately invalid Blu-ray metadata");
            Check(fault!.Contains("AACS") || fault.Contains("protection metadata"),"invalid marker identifies protection issue");
            CaptureApp("protection");Key(Keys.Escape);
        }
        if(mode is "all" or "files")
        {
            var normal=Bounds;
            Size=MinimumSize;await Task.Delay(150);CaptureApp("compact");
            Bounds=normal;
            ToggleMax();
            await Task.Delay(200);
            Record($"Maximize {WindowState} bounds {Bounds} work area {Screen.FromControl(this).WorkingArea}");
            ToggleMax();
            await Task.Delay(150);
            Check(Bounds==normal,"restored normal window");
            MediaMenu();await Task.Delay(100);
            Check(popup?.Visible==true,"media menu opens");MenuPicture("media-menu");popup!.Close();
            Shortcuts();await Task.Delay(100);
            Check(popup?.Visible==true,"shortcut menu opens");MenuPicture("shortcuts-menu");popup!.Close();
            Key(Keys.M);
            Drop([FileAt("Chapters.mkv")]);
            await Until(VisibleVideo,"real MKV playback",22000);
            Check(state.Muted,"player muted");
            Check(state.AudioTracks.Count(x=>x.Id>=0)==2 && state.Chapters.Count==4 && state.SubtitleTracks.Count(x=>x.Id>=0)==1,"tracks loaded");
            await Until(()=>state.Time>3000,"playback advanced");
            await DecodeFrame("frame-a");await Task.Delay(720);await DecodeFrame("frame-b");
            Check(!System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(WindowTest.Target,"frame-a.png"))).
                SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(WindowTest.Target,"frame-b.png")))),"two distinct decoded video frames");
            for(int i=1;i<=6;i++)
            {
                Press(Keys.Space);
                await Until(()=>state.Status=="Paused","Space pause "+i);
                long before=state.Time;
                if(i==1){CaptureApp("paused");await Task.Delay(680);}else await Task.Delay(150);
                Check(state.Time==before && !home.Visible && Application.OpenForms.Count==1 && popup==null,"stable pause, no dialog or overlay");
                Press(Keys.Space);
                await Until(()=>state.Status=="Playing","Space resume "+i);
                await Until(()=>state.Time>before+90,"clock resumed");
            }
            Press(Keys.Right);await Until(()=>state.Time>30000,"right arrow +30s");
            Press(Keys.Left);await Until(()=>state.Time<18000,"left arrow -30s");
            SendMessage(timeline.Handle,0x201,1,(nint)(timeline.Width/5 + (10<<16)));
            SendMessage(timeline.Handle,0x200,1,(nint)(timeline.Width*2/3+(10<<16)));
            SendMessage(timeline.Handle,0x202,0,(nint)(timeline.Width*2/3+(10<<16)));
            await Until(()=>state.Time>58000 && state.Time<66000,"mouse scrub to two thirds");
            Key(Keys.P);await Until(()=>state.Chapter==1,"previous chapter");
            Key(Keys.N);await Until(()=>state.Chapter==2,"next chapter");
            int first=state.Audio;
            Key(Keys.A);await Until(()=>state.Audio>=0 && state.Audio!=first,"audio switch");
            Key(Keys.V);await Until(()=>state.Subtitle>=0,"subtitles on");
            Key(Keys.V);await Until(()=>state.Subtitle==-1,"subtitles off");
            Drop([FileAt("Captions.srt")]);await Until(()=>state.SubtitleTracks.Count>=3 && state.Subtitle>=0,"external subtitle via drop");
            Key(Keys.Down);await Until(()=>state.Volume==95&&!state.Muted,"volume keys and unmute");
            Key(Keys.M);await Until(()=>state.Muted,"mute key");
            Key(Keys.C);await Task.Delay(100);Check(popup?.Visible==true,"chapters menu");MenuPicture("chapter-menu");popup!.Close();
            int pics=state.DisplayedPictures;
            Press(Keys.F);await Until(()=>fullscreen,"full screen key");
            await Until(()=>hidden,"full-screen controls hide",6500);
            Check(Bounds==Screen.FromControl(this).Bounds && video.Bounds==ClientRectangle,"video fills the monitor");
            await Until(()=>state.DisplayedPictures>pics+6,"full-screen rendering advances");
            Press(Keys.Escape);await Until(()=>!fullscreen,"Escape exits full screen");
            Check(Bounds==normal && header.Visible && transport.Visible,"window placement restored");
            Drop([FileAt("Sample.mp4")]);await Until(()=>VisibleVideo()&&current?.Name=="Sample.mp4","switch to MP4");
            Key(Keys.Control|Keys.S);await Until(()=>player.Snapshot().Status=="Stopped" && !active && home.Visible,"Ctrl+S releases the player");
            using(File.Open(FileAt("Sample.mp4"),FileMode.Open,FileAccess.Read,FileShare.None))Record("PASS released file handle");
            Drop([FileAt("Silence.flac")]);await Until(()=>state.DecodedAudio>4 && home.Visible && active,"audio only");
            CaptureApp("audio");
            LoadPaths([FileAt("Formats")]);
            await Until(()=>items.Count>=11 && state.Status=="Playing","folder queue");
            Key(Keys.Control|Keys.Right);await Until(()=>index==1 && state.Status=="Playing","next file");
            LoadPaths([FileAt("Broken.mp4")]);
            await Until(()=>fault!=null,"corrupt file is reported");
            CaptureApp("error");
            Key(Keys.Escape);Check(fault==null&&disc.Visible,"inline error dismissed");
            for(int i=0;i<8;i++){LoadPaths([FileAt("Chapters.mkv")]);Key(Keys.Control|Keys.S);}
            await Task.Delay(350);
            Check(!active && !opening && player.Snapshot().Status=="Stopped","canceled opens cannot resume");
            LoadPaths([FileAt("UHD.mkv")]);await Until(VisibleVideo,"4K HEVC playback");
            await Until(()=>state.Decoder!=null,"GPU decode reported");
            Key(Keys.Control|Keys.S);await Until(()=>player.Snapshot().Status=="Stopped","HEVC stop");
        }
        if(mode is "all" or "discs")await DiscChecks(fixture);
    }
    private async Task DiscChecks(string fixture)
    {
        foreach(string name in new[]{"DVD","BluRay","UHD-BD"})
        {
            string root=Path.Combine(fixture,name);
            Drop([Path.Combine(root,name=="DVD"?"VIDEO_TS":"BDMV")]);
            await Until(()=>state.Status=="Playing" && !home.Visible && state.DisplayedPictures>4,name+" displayed",23000);
            Check(state.Titles.Count>0 && state.Chapters.Count>=3,name+" disc structure");
            if(name=="DVD")
            {
                Check(state.Titles.Select(Duration).SequenceEqual(new long[]{72000,24000}),"DVD durations");
                SelectTitle(1);await Until(()=>state.Title==1 && state.Length==24000 && state.Chapters.Count==2,"second DVD title");
                SelectTitle(0);await Until(()=>state.Title==0 && state.Length==72000 && state.Chapters.Count==3,"first DVD title");
            }
            Key(Keys.Space);await Until(()=>state.Status=="Paused",name+" pause");
            Seek(32000);await Until(()=>state.Time>30000,name+" seek while paused");
            Key(Keys.Space);await Until(()=>state.Status=="Playing",name+" resume");
            int f=state.DisplayedPictures;
            await Until(()=>state.DisplayedPictures>f+5,name+" video after resume",18000);
            Key(Keys.Control|Keys.S);
            await Until(()=>player.Snapshot().Status=="Stopped",name+" released");
            var all=Directory.GetFiles(root,"*",SearchOption.AllDirectories);
            foreach(string path in all)using(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None)){}
            Record($"PASS {name} released all {all.Length} handles");
        }
    }
}

