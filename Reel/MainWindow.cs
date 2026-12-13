using Reel.Playback;
using Reel.Optical;
using System.Runtime.InteropServices;
using Timer=System.Windows.Forms.Timer;

namespace Reel;

internal sealed partial class MainWindow : Form
{
    private readonly Strip header=new(),transport=new();
    private readonly Panel video=new(){BackColor=Color.Black,Enabled=false,TabStop=false};
    private readonly Artwork home=new();
    private readonly Rail timeline=new(){AccessibleName="Position",IsTimeline=true}, gain=new(){AccessibleName="Player volume"};
    private readonly ToolTip tips=new(){InitialDelay=730,ReshowDelay=300,AutoPopDelay=3000,ShowAlways=false};
    private readonly Timer timer=new(){Interval=125};
    private readonly Bitmap mark;
    private readonly Command media,playback,tracks,queue,keys,min,max,close,disc,files,folder,play,back,forward,prev,next,
        stop,sound,subs,audio,chapters,full,dismiss;
    private readonly List<Item> items=[];
    private readonly string[] initial;
    private readonly Action<string> log;
    private readonly DiscDatabase? database;
    private readonly CancellationTokenSource updateStop=new();
    private Task startupUpdate=Task.CompletedTask;
    private Player player=null!;
    private PlaybackState state=new();
    private Item? current;
    private int index=-1;
    private bool ready,closing,closed,fullscreen,hidden,active,opening,selectedDvdTitle;
    private int volume=100;
    private bool muted;
    private string? fault;
    private string[] pendingRoots=[];
    private CancellationTokenSource? probe;
    private DiscStartup? startup;
    private readonly bool saveTiming;
    private WindowStateInfo saved;
    private long touched,seekTarget=-1,seekUntil;
    private Point lastPointer;
    private bool cursorHidden;
    private double? preview;
    private ContextMenuStrip? popup;
    private readonly record struct WindowStateInfo(FormWindowState State,Rectangle Bounds);

    internal MainWindow(string[] paths,Action<string>? diagnostics=null,DiscDatabase? database=null)
    {
        this.database=database;
        initial=paths;
        log=diagnostics??(_=>{});
        saveTiming=diagnostics==null;
        Text="Reel";
        AutoScaleMode=AutoScaleMode.None;
        BackColor=Color.Black;ForeColor=Ui.Bright;
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.CenterScreen;
        KeyPreview=true;
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        using var ico=new Icon(Icon!,48,48);
        mark=ico.ToBitmap();
        Controls.AddRange([header,transport,home,video]);
        home.Detail="or drop files anywhere";
        header.BackColor=Ui.Ink;
        Command Btn(Control parent,Symbol icon,string title,Action handler,Face style=Face.Transport,string hint="")
        {
            var c=new Command(icon,title,style,handler){Hint=hint};
            if(style is Face.Transport or Face.BigPlay or Face.Plain)tips.SetToolTip(c,title);
            parent.Controls.Add(c);return c;
        }
        media=Btn(header,Symbol.None,"Media",MediaMenu,Face.Menu);
        playback=Btn(header,Symbol.None,"Playback",PlaybackMenu,Face.Menu);
        tracks=Btn(header,Symbol.None,"Tracks",TracksMenu,Face.Menu);
        keys=Btn(header,Symbol.Help,"Keyboard shortcuts  (F1)",Shortcuts,Face.Plain);
        queue=Btn(header,Symbol.Queue,"Play queue  (Ctrl+L)",QueueMenu,Face.Plain);
        min=Btn(header,Symbol.Minimize,"Minimize",()=>WindowState=FormWindowState.Minimized,Face.Caption);
        max=Btn(header,Symbol.Maximize,"Maximize",ToggleMax,Face.Caption);
        close=Btn(header,Symbol.Close,"Close",Close,Face.Caption);
        disc=Btn(home,Symbol.Disc,"Open disc",OpenDisc,Face.Primary,"Ctrl+D");
        files=Btn(home,Symbol.Files,"Open file",OpenFiles,Face.Action,"Ctrl+O");
        folder=Btn(home,Symbol.Folder,"Open folder",OpenFolder,Face.Action,"Ctrl+Shift+O");
        dismiss=Btn(home,Symbol.Close,"Dismiss",Stop,Face.Plain);
        dismiss.Visible=false;
        stop=Btn(transport,Symbol.Stop,"Stop  (Ctrl+S)",Stop);
        sound=Btn(transport,Symbol.Sound,"Mute  (M)",ToggleMute);
        prev=Btn(transport,Symbol.Previous,"Previous chapter or item  (P)",()=>Step(-1));
        back=Btn(transport,Symbol.Back,"Back 30 seconds  (←)",()=>Skip(-30000));
        play=Btn(transport,Symbol.Play,"Play / pause  (Space)",PlayPause,Face.BigPlay);
        forward=Btn(transport,Symbol.Forward,"Forward 30 seconds  (→)",()=>Skip(30000));
        next=Btn(transport,Symbol.Next,"Next chapter or item  (N)",()=>Step(1));
        audio=Btn(transport,Symbol.Audio,"Audio track  (A)",AudioMenu);
        subs=Btn(transport,Symbol.Captions,"Subtitles  (V)",SubtitleMenu);
        chapters=Btn(transport,Symbol.Chapters,"Titles and chapters  (C)",ChapterMenu);
        full=Btn(transport,Symbol.Full,"Full screen  (F)",ToggleFull);
        transport.Controls.AddRange([timeline,gain]);
        timeline.Commit=q=>Seek((long)(q*state.Length));
        timeline.Preview=q=>{preview=q;transport.Invalidate();};
        timeline.LeavePreview=()=>{preview=null;transport.Invalidate();};
        gain.Commit=q=>Volume((int)Math.Round(q*100));
        gain.Fraction=1;
        header.Paint+=DrawHeader;
        transport.Paint+=DrawTransport;
        header.MouseDoubleClick+=(_,e)=>{if(e.Button==MouseButtons.Left)ToggleMax();};
        header.MouseDown+=(_,e)=>{
            if(e.Button==MouseButtons.Left && !fullscreen) { ReleaseCapture();SendMessage(Handle,0xA1,2,0); }
            if(e.Button==MouseButtons.Right)MediaMenu();
        };
        MouseDoubleClick+=(_,e)=>{if(e.Button==MouseButtons.Left)ToggleFull();};
        MouseClick+=(_,e)=>{if(e.Button==MouseButtons.Right)TracksMenu();};
        MouseWheel+=(_,e)=>Volume(volume+Math.Sign(e.Delta)*5);
        home.MouseDoubleClick+=(_,e)=>{if(e.Button==MouseButtons.Left && active)ToggleFull();};
        AllowDrop=true;
        DragEnter+=(_,e)=>e.Effect=e.Data?.GetDataPresent(DataFormats.FileDrop)==true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop+=(_,e)=>{if(e.Data?.GetData(DataFormats.FileDrop) is string[] data)LoadPaths(data);};
        timer.Tick+=(_,_)=>UpdateState();
        ready=true;
        SizeForDisplay();
        Size=new Size(Math.Min(this.U(1120),Screen.FromControl(this).WorkingArea.Width),
            Math.Min(this.U(710),Screen.FromControl(this).WorkingArea.Height));
        Arrange();
    }
    private void SizeForDisplay()=>MinimumSize=new Size(this.U(720),this.U(430));
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if(ready){SizeForDisplay();Arrange();}
    }
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        player=new Player(video.Handle,log){DatabasePath=()=>database?.ActivePath};
        player.Prepare();
        if(database!=null)startupUpdate=database.CheckOnStartupAsync(updateStop.Token);
        timer.Start();
        UpdateState();
        if(initial.Length==0)return;
        if(!Reel.StartPosition.TryParse(initial,out var inputs,out int startSeconds,out var initialVolume))
        {
            Fail(Reel.StartPosition.Usage);
            return;
        }
        if(initialVolume is int level)Volume(level);
        if(inputs.Length==0)return;
        var paths=inputs.Select(p=>Path.IsPathFullyQualified(p)?p:Path.GetFullPath(p)).ToArray();
        LoadPaths(paths,startSeconds:startSeconds);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if(ready && WindowState!=FormWindowState.Minimized)Arrange();
    }
    private bool SingleRow=>fullscreen && ClientSize.Width>=this.U(840);
    private void Arrange()
    {
        int d(float n)=>this.U(n);
        int w=ClientSize.Width,h=ClientSize.Height,top=fullscreen?0:d(50),bottom=d(SingleRow?58:102);
        if(w<=0||h<=0)return;
        SuspendLayout();
        header.Visible=!fullscreen;
        header.SetBounds(0,0,w,top);
        int barWidth=SingleRow?Math.Min(w-d(32),d(1120)):w;
        transport.SetBounds((w-barWidth)/2,h-bottom-(SingleRow?d(16):0),barWidth,bottom);
        if(SingleRow)
        {
            using var outline=new System.Drawing.Drawing2D.GraphicsPath();
            outline.AddRoundedRectangle(transport.ClientRectangle,new Size(d(14),d(14)));
            transport.Region=new Region(outline);
        }
        else transport.Region=null;
        transport.Visible=!hidden;
        // Reserve no picture space for the floating controls, even while scrubbing.
        video.SetBounds(0,top,w,Math.Max(1,fullscreen?h:h-top-bottom));
        home.Bounds=video.Bounds;
        header.BringToFront();transport.BringToFront();
        media.SetBounds(d(110),d(8),d(63),d(34));
        playback.SetBounds(d(173),d(8),d(82),d(34));
        tracks.SetBounds(d(255),d(8),d(63),d(34));
        keys.SetBounds(w-d(239),d(7),d(38),d(36));
        queue.SetBounds(w-d(198),d(7),d(38),d(36));
        min.SetBounds(w-d(138),0,d(46),d(50));max.SetBounds(w-d(92),0,d(46),d(50));close.SetBounds(w-d(46),0,d(46),d(50));
        max.Glyph=WindowState==FormWindowState.Maximized || fullscreen?Symbol.Restore:Symbol.Maximize;
        int left=home.StartX,y=home.ActionsTop;
        disc.SetBounds(left,y,d(277),d(50));
        files.SetBounds(left,y+d(60),d(277),d(50));
        folder.SetBounds(left,y+d(120),d(277),d(50));
        dismiss.SetBounds(home.Width-d(50),d(12),d(36),d(36));
        if(SingleRow)ArrangeSingleRow();
        else ArrangeTwoRows();
        ResumeLayout(false);
        header.Invalidate(true);transport.Invalidate(true);
    }

    private void ArrangeSingleRow()
    {
        int d(float n)=>this.U(n);
        int w=transport.Width,cy=transport.Height/2;
        void Button(Command button,int x,int size=36)
        {
            int side=d(size);
            button.SetBounds(x,cy-side/2,side,side);
        }
        Button(stop,d(10));Button(prev,d(48));Button(back,d(86));
        Button(play,d(128),40);
        Button(forward,d(174));Button(next,d(212));
        timeline.SetBounds(d(310),cy-d(14),w-d(310)-d(360),d(28));
        Button(sound,w-d(294));
        gain.SetBounds(w-d(256),cy-d(14),d(84),d(28));
        Button(audio,w-d(156));Button(subs,w-d(120));
        Button(chapters,w-d(84));Button(full,w-d(48));
    }

    private void ArrangeTwoRows()
    {
        int d(float n)=>this.U(n);
        int w=transport.Width,mid=w/2,cy=d(61);
        timeline.SetBounds(d(77),d(5),w-d(154),d(25));
        stop.SetBounds(d(16),cy-d(19),d(38),d(38));
        sound.SetBounds(d(66),cy-d(19),d(38),d(38));
        gain.SetBounds(d(104),cy-d(13),w<d(850)?d(68):d(103),d(26));
        play.SetBounds(mid-d(25),cy-d(25),d(50),d(50));
        back.SetBounds(mid-d(78),cy-d(21),d(42),d(42));
        forward.SetBounds(mid+d(36),cy-d(21),d(42),d(42));
        prev.SetBounds(mid-d(123),cy-d(21),d(42),d(42));
        next.SetBounds(mid+d(81),cy-d(21),d(42),d(42));
        full.SetBounds(w-d(54),cy-d(19),d(38),d(38));
        chapters.SetBounds(w-d(105),cy-d(19),d(38),d(38));
        subs.SetBounds(w-d(146),cy-d(19),d(38),d(38));
        audio.SetBounds(w-d(187),cy-d(19),d(38),d(38));
    }

    private void DrawHeader(object? sender,PaintEventArgs e)
    {
        var g=e.Graphics;int d(float n)=>this.U(n);
        g.DrawImage(mark,d(18),d(12),d(26),d(26));
        Ui.Text(g,"Reel",new Rectangle(d(51),0,d(50),header.Height),Ui.Bright,13,true);
        using var pen=new Pen(Ui.Edge);
        g.DrawLine(pen,d(101),d(15),d(101),d(35));
        g.DrawLine(pen,header.Width-d(150),d(15),header.Width-d(150),d(35));
        if(current!=null)
        {
            string label=current.Name;
            if(items.Count>1)label=$"{index+1} / {items.Count}     {label}";
            Ui.Text(g,label,new Rectangle(d(329),0,header.Width-d(582),header.Height),Ui.Muted,9.5f,false,TextFormatFlags.HorizontalCenter);
        }
    }

    private static string TimeText(long ms)
    {
        long s=Math.Max(0,ms/1000);
        return s>=3600?$"{s/3600}:{s/60%60:00}:{s%60:00}":$"{s/60:00}:{s%60:00}";
    }
    private void DrawTransport(object? sender,PaintEventArgs e)
    {
        var g=e.Graphics;int d(float n)=>this.U(n);
        int w=transport.Width;
        long ms=preview is double q ? (long)(state.Length*q) : Position;
        if(SingleRow)
        {
            Ui.Text(g,TimeText(ms),new Rectangle(timeline.Left-d(62),0,d(62),transport.Height),preview!=null?Ui.Accent:Ui.Muted,9.5f,false,TextFormatFlags.HorizontalCenter);
            Ui.Text(g,TimeText(state.Length),new Rectangle(timeline.Right,0,d(62),transport.Height),Ui.Muted,9.5f,false,TextFormatFlags.HorizontalCenter);
            using var separator=new Pen(Ui.Edge);
            g.DrawLine(separator,w-d(164),d(19),w-d(164),d(39));
            return;
        }
        Ui.Text(g,TimeText(ms),new Rectangle(0,d(4),d(75),d(26)),preview!=null?Ui.Accent:Ui.Muted,9.5f,false,TextFormatFlags.HorizontalCenter);
        Ui.Text(g,TimeText(state.Length),new Rectangle(w-d(75),d(4),d(75),d(26)),Ui.Muted,9.5f,false,TextFormatFlags.HorizontalCenter);
        using var p=new Pen(Ui.Edge);
        g.DrawLine(p,d(60),d(51),d(60),d(71));
        g.DrawLine(p,w-d(60),d(51),w-d(60),d(71));
        if(w>=d(810))Ui.Text(g,$"{volume}%",new Rectangle(gain.Right+d(5),d(43),d(50),d(36)),Ui.Muted,9.5f);
    }

    private void ArtworkState(string title="",string detail="or drop files anywhere",Symbol emblem=Symbol.None)
    {
        if(home.Title==title && home.Detail==detail && home.Emblem==emblem)return;
        home.Title=title;home.Detail=detail;home.Emblem=emblem;
        disc.Visible=files.Visible=folder.Visible=title.Length==0;
        dismiss.Visible=emblem==Symbol.Alert;
        home.Invalidate(true);
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        if(!closed && player!=null)
        {
            e.Cancel=true;
            if(closing)return;
            closing=true;
            probe?.Cancel();updateStop.Cancel();timer.Stop();
            popup?.Close();
            await Task.Yield();
            try{await Task.WhenAll(player.CloseAsync(),startupUpdate);}
            finally{closed=true;Close();}
            return;
        }
        base.OnFormClosing(e);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)
        {
            updateStop.Dispose();
            timer.Dispose();tips.Dispose();mark.Dispose();probe?.Dispose();popup?.Dispose();
            if(player!=null && closed)player.Dispose();
        }
        base.Dispose(disposing);
    }
}

