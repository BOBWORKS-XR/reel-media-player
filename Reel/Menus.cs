using Reel.Playback;
using Reel.Optical;

namespace Reel;

internal sealed partial class MainWindow
{
    private sealed class Palette : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground=>Ui.Bar;
        public override Color ImageMarginGradientBegin=>Ui.Bar;
        public override Color ImageMarginGradientMiddle=>Ui.Bar;
        public override Color ImageMarginGradientEnd=>Ui.Bar;
        public override Color MenuBorder=>Ui.Edge;
        public override Color MenuItemSelected=>Ui.Hover;
        public override Color MenuItemBorder=>Ui.Hover;
        public override Color MenuItemSelectedGradientBegin=>Ui.Hover;
        public override Color MenuItemSelectedGradientEnd=>Ui.Hover;
        public override Color MenuItemPressedGradientBegin=>Ui.Hover;
        public override Color MenuItemPressedGradientEnd=>Ui.Hover;
        public override Color MenuItemPressedGradientMiddle=>Ui.Hover;
        public override Color SeparatorDark=>Ui.Edge;
        public override Color SeparatorLight=>Ui.Bar;
        public override Color CheckBackground=>Ui.Hover;
        public override Color CheckSelectedBackground=>Ui.Hover;
    }
    private sealed class MenuRenderer() : ToolStripProfessionalRenderer(new Palette())
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            // Keep the label and shortcut columns, but center both in the padded row.
            var bounds=e.TextRectangle;
            e.TextRectangle=new Rectangle(bounds.Left,0,bounds.Width,e.Item.Height);
            e.TextFormat=(e.TextFormat & ~TextFormatFlags.Bottom) | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            if(!e.Item.Enabled)
            {
                TextRenderer.DrawText(e.Graphics,e.Text,e.TextFont,e.TextRectangle,Ui.Muted,e.TextFormat);
                return;
            }
            e.TextColor=Ui.Bright;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor=Ui.Muted;base.OnRenderArrow(e);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r=e.ImageRectangle;
            using var brush=new SolidBrush(Ui.Accent);
            e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int n=Math.Max(4,r.Height/2);
            e.Graphics.FillEllipse(brush,r.X+(r.Width-n)/2,(e.Item.Height-n)/2f,n,n);
        }
    }

    private void ShowMenu(Control anchor,Action<ContextMenuStrip> build)
    {
        var menu=new ContextMenuStrip{Renderer=new MenuRenderer(),BackColor=Ui.Bar,ForeColor=Ui.Bright,
            ShowImageMargin=false,ShowCheckMargin=true,Font=Ui.Font(10)};
        build(menu);
        popup=menu;
        menu.Closed+=(_,_)=>{
            if(ReferenceEquals(popup,menu))popup=null;
            if(!closing && IsHandleCreated)BeginInvoke(()=>{menu.Font.Dispose();menu.Dispose();});
        };
        // Keyboard and right-click menus also need an anchor when the bar is hidden.
        if(fullscreen)
        {
            var button=anchor.Parent==transport ? anchor : chapters;
            menu.Show(this,new Point(transport.Left+button.Left,transport.Top-this.U(5)),ToolStripDropDownDirection.AboveRight);
            return;
        }
        bool above=anchor.Parent==transport;
        menu.Show(anchor,new Point(0,above?-this.U(5):anchor.Height+this.U(3)),
            above?ToolStripDropDownDirection.AboveRight:ToolStripDropDownDirection.BelowRight);
    }
    private ToolStripMenuItem Row(ToolStripItemCollection group,string text,Action? action=null,string key="",bool selected=false)
    {
        var item=new ToolStripMenuItem(text.Replace("&","&&")){ShortcutKeyDisplayString=key,Enabled=action!=null,
            Checked=selected,Padding=new Padding(this.U(2),this.U(5),this.U(7),this.U(5)),BackColor=Ui.Bar,ForeColor=Ui.Bright};
        if(action!=null)item.Click+=(_,_)=>action();
        group.Add(item);return item;
    }
    private ToolStripItemCollection Group(ToolStripItemCollection rows,string label)
    {
        var sub=Row(rows,label);
        sub.Enabled=true;
        var dropdown=(ToolStripDropDownMenu)sub.DropDown;
        dropdown.ShowCheckMargin=true;dropdown.ShowImageMargin=false;
        dropdown.BackColor=Ui.Bar;dropdown.Renderer=new MenuRenderer();
        return sub.DropDownItems;
    }
    private static void Line(ToolStripItemCollection items)=>items.Add(new ToolStripSeparator());
    private void DriveItems(ToolStripItemCollection rows)
    {
        var drives=Discs.Drives();
        if(drives.Length==0)Row(rows,"No optical drives detected");
        foreach(var root in drives)Row(rows,$"Open disc   {root[..2]}",()=>LoadPaths([root],drives),drives.Length==1?"Ctrl+D":"");
        Row(rows,"Open disc folder…",OpenFolder);
    }
    private void MediaMenu()=>ShowMenu(media,m=>
    {
        var rows=m.Items;
        Row(rows,"Open file…",OpenFiles,"Ctrl+O");
        Row(rows,"Open folder…",OpenFolder,"Ctrl+Shift+O");
        Line(rows);DriveItems(rows);Line(rows);
        if(database!=null)Row(rows,"Disc database…",()=>{
            using var settings=new DatabaseWindow(database,false);
            settings.ShowDialog(this);
        });
        Row(rows,"Export…",OpenExport,"Ctrl+E");
        Row(rows,"Keyboard shortcuts",Shortcuts,"F1");
        Row(rows,"Exit",Close,"Alt+F4");
    });
    private void PlaybackMenu()=>ShowMenu(playback,m=>
    {
        var rows=m.Items;
        Row(rows,active && state.Status!="Paused"?"Pause":"Play",PlayPause,"Space");
        Row(rows,"Stop",active||opening?Stop:null,"Ctrl+S");
        Line(rows);
        Row(rows,"Back 30 seconds",timeline.Enabled?()=>Skip(-30000):null,"←");
        Row(rows,"Forward 30 seconds",timeline.Enabled?()=>Skip(30000):null,"→");
        var speeds=Group(rows,"Speed");
        foreach(float rate in new float[]{.5f,.75f,1,1.25f,1.5f,1.75f,2})
            Row(speeds,rate==1?"Normal":$"{rate:0.##}×",active?()=>player.SetRate(rate):null,"",state.Rate==rate);
        FillTitles(Group(rows,"Titles"));FillChapters(Group(rows,"Chapters"));
        Line(rows);Row(rows,fullscreen?"Exit full screen":"Full screen",active?ToggleFull:null,"F");
    });
    private void TracksMenu()=>ShowMenu(tracks,m=>
    {
        FillAudio(Group(m.Items,"Audio"));
        FillSubtitles(Group(m.Items,"Subtitles"));
        FillTitles(Group(m.Items,"Titles"));
        FillChapters(Group(m.Items,"Chapters"));
    });
    private void AudioMenu()=>ShowMenu(audio,m=>FillAudio(m.Items));
    private void SubtitleMenu()=>ShowMenu(subs,m=>FillSubtitles(m.Items));
    private void ChapterMenu()=>ShowMenu(chapters,m=>
    {
        FillTitles(Group(m.Items,"Titles"));Line(m.Items);FillChapters(m.Items);
    });
    private static string Clean(string name)=>name.Trim() is string t && t.Length>58?t[..55]+"…":name.Trim();
    private void FillAudio(ToolStripItemCollection rows)
    {
        if(state.AudioTracks.Count==0)Row(rows,"No audio tracks");
        foreach(var t in state.AudioTracks)Row(rows,Clean(t.Name),()=>player.SelectAudio(t.Id),"",state.Audio==t.Id);
    }
    private void FillSubtitles(ToolStripItemCollection rows)
    {
        foreach(var t in state.SubtitleTracks)Row(rows,Clean(t.Name),()=>player.SelectSubtitle(t.Id),"",state.Subtitle==t.Id);
        if(state.SubtitleTracks.Count>0)Line(rows);
        Row(rows,"Add subtitle file…",active?AddSubtitle:null,"Ctrl+T");
    }
    private void FillTitles(ToolStripItemCollection rows)
    {
        if(!state.Titles.Any(x=>!x.IsMenu))Row(rows,"No alternate titles");
        foreach(var t in state.Titles.Where(x=>!x.IsMenu))
            Row(rows,Clean(t.Name),()=>SelectTitle(t.Id),Duration(t)>0?TimeText(Duration(t)):"",state.Title==t.Id);
    }
    private void FillChapters(ToolStripItemCollection rows)
    {
        if(state.Chapters.Count==0)Row(rows,"No chapters");
        foreach(var c in state.Chapters)
            Row(rows,Clean(c.Name),()=>SelectChapter(c.Id),c.Offset>0?TimeText(c.Offset):"",c.Id==state.Chapter);
    }
    private void QueueMenu()=>ShowMenu(queue,m=>
    {
        if(items.Count==0)Row(m.Items,"Queue is empty");
        else
        {
            void Page(ToolStripItemCollection group,int start,int end)
            {
                for(int i=start;i<end;i++)
                {
                    int n=i;
                    Row(group,$"{i+1}     {Clean(items[i].Name)}",()=>StartItem(n),"",n==index);
                }
            }
            if(items.Count<=25)Page(m.Items,0,items.Count);
            else for(int n=0;n<items.Count;n+=25)
            {
                int start=n,end=Math.Min(n+25,items.Count);
                var page=Group(m.Items,$"{start+1} – {end}");
                Row(page,"Loading…");
                ((ToolStripMenuItem)m.Items[m.Items.Count-1]).DropDownOpening+=(_,_)=>{
                    page.Clear();Page(page,start,Math.Min(end,items.Count));
                };
            }
            Line(m.Items);Row(m.Items,"Clear queue",()=>{items.Clear();index=-1;Stop();});
        }
        Row(m.Items,"Open files…",OpenFiles,"Ctrl+O");
    });
    private void Shortcuts()=>ShowMenu(keys,m=>
    {
        var rows=m.Items;
        foreach(var (label,key) in new (string,string)[]{
            ("Open disc","Ctrl+D"),("Open files","Ctrl+O"),("Open folder","Ctrl+Shift+O"),("Export","Ctrl+E"),
            ("Play or pause","Space"),("Stop and release","Ctrl+S"),("Skip 30 seconds","← / →"),
            ("Skip 5 seconds","Shift+← / →"),("Previous or next chapter","P / N"),("Previous or next file","Ctrl+← / →"),
            ("Audio / subtitles","A / V"),("Add subtitles","Ctrl+T"),("Chapters and titles","C"),
            ("Volume / mute","↑ ↓ / M"),("Play queue","Ctrl+L"),("Full screen / exit","F / Esc")})
            Row(rows,label,null,key);
    });
}

