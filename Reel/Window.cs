using System.Runtime.InteropServices;
using Reel.Optical;

namespace Reel;

internal sealed partial class MainWindow
{
    private void ToggleMax()
    {
        if(fullscreen)ToggleFull();
        else WindowState=WindowState==FormWindowState.Maximized?FormWindowState.Normal:FormWindowState.Maximized;
    }
    private void ToggleFull()
    {
        if(!active && !fullscreen)return;
        if(!fullscreen)
        {
            var monitor=Screen.FromControl(this);
            saved=new(WindowState,WindowState==FormWindowState.Normal?Bounds:RestoreBounds);
            WindowState=FormWindowState.Normal;
            fullscreen=true;hidden=true;tips.Active=false;
            Bounds=monitor.Bounds;
            touched=Environment.TickCount64;lastPointer=Cursor.Position;
        }
        else
        {
            fullscreen=false;hidden=false;tips.Active=true;
            HidePointer(false);
            Bounds=saved.Bounds;
            WindowState=saved.State;
        }
        Arrange();
        log(fullscreen?"Full screen":"Windowed");
    }
    private bool OverPlayer(Point screen)
    {
        nint target=WindowFromPoint(screen);
        return target==Handle || IsChild(Handle,target);
    }
    private void HidePointer(bool hide)
    {
        if(cursorHidden==hide)return;
        cursorHidden=hide;
        if(Form.ActiveForm==this && OverPlayer(Cursor.Position))SetCursor(hide?0:Cursors.Default.Handle);
    }
    private void CheckChrome()
    {
        if(fullscreen)CheckChrome(Cursor.Position,Environment.TickCount64);
    }
    private void CheckChrome(Point screen,long now)
    {
        bool moved=screen!=lastPointer;
        lastPointer=screen;
        bool busy=popup?.Visible==true || timeline.Dragging || gain.Dragging ||
            (!hidden && transport.Controls.Cast<Control>().Any(c=>c.Capture));
        if(moved || busy)touched=now;
        if(busy){HidePointer(false);return;}

        // Hit-test the actual player, including the gap directly below the bar.
        // Another window or monitor at the same coordinates must not wake it.
        var local=PointToClient(screen);
        bool over=ClientRectangle.Contains(local) && OverPlayer(screen);
        bool idle=now-touched>2200;
        bool reveal=over && !idle && (moved || !hidden) &&
            local.X>=transport.Left && local.X<transport.Right && local.Y>=transport.Top;
        HidePointer(over && idle && state.HasVideo && Form.ActiveForm==this);
        if(hidden==!reveal)return;
        hidden=!reveal;
        tips.Active=reveal;
        transport.Visible=reveal;
        if(reveal)transport.Invalidate(true);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        if(!ready||closing||player==null)return base.ProcessCmdKey(ref msg,key);
        if(popup?.Visible==true)return base.ProcessCmdKey(ref msg,key);
        if((msg.LParam.ToInt64() & 1L<<30)!=0 && key is Keys.Space or Keys.F or Keys.F11 or Keys.M or Keys.Enter)
            return true;
        switch(key)
        {
            case Keys.Control|Keys.O:OpenFiles();break;
            case Keys.Control|Keys.Shift|Keys.O:OpenFolder();break;
            case Keys.Control|Keys.D:OpenDisc();break;
            case Keys.Control|Keys.E:OpenExport();break;
            case Keys.Control|Keys.S:case Keys.MediaStop:Stop();break;
            case Keys.Control|Keys.L:QueueMenu();break;
            case Keys.Control|Keys.T:if(active)AddSubtitle();break;
            case Keys.Space:case Keys.MediaPlayPause:PlayPause();break;
            case Keys.Right:Skip(30000);break;
            case Keys.Left:Skip(-30000);break;
            case Keys.Shift|Keys.Right:Skip(5000);break;
            case Keys.Shift|Keys.Left:Skip(-5000);break;
            case Keys.Home:Seek(0);break;
            case Keys.Up:Volume(volume+5);break;
            case Keys.Down:Volume(volume-5);break;
            case Keys.M:ToggleMute();break;
            case Keys.N:case Keys.PageDown:case Keys.MediaNextTrack:Step(1);break;
            case Keys.P:case Keys.PageUp:case Keys.MediaPreviousTrack:Step(-1);break;
            case Keys.Control|Keys.Right:StartItem(index+1);break;
            case Keys.Control|Keys.Left:StartItem(index-1);break;
            case Keys.C:if(active)ChapterMenu();break;
            case Keys.A:Cycle(state.AudioTracks.Where(t=>t.Id>=0).ToArray(),state.Audio,player.SelectAudio);break;
            case Keys.V:Cycle(state.SubtitleTracks,state.Subtitle,player.SelectSubtitle);break;
            case Keys.F:case Keys.F11:case Keys.Alt|Keys.Enter:ToggleFull();break;
            case Keys.Escape:
                if(fullscreen)ToggleFull();
                else if(fault!=null||opening)Stop();
                break;
            case Keys.F1:Shortcuts();break;
            default:return base.ProcessCmdKey(ref msg,key);
        }
        return true;
    }

    // Preserve native resizing and Windows snap while drawing the title bar in the client area.
    protected override CreateParams CreateParams
    {
        get
        {
            var p=base.CreateParams;
            p.Style|=0x00040000|0x00020000|0x00010000|0x00080000;
            return p;
        }
    }
    internal int Edge(Point p)
    {
        if(fullscreen||WindowState!=FormWindowState.Normal)return 0;
        int n=this.U(6);
        bool l=p.X<n,r=p.X>=ClientSize.Width-n,t=p.Y<n,b=p.Y>=ClientSize.Height-n;
        return t?(l?13:r?14:12):b?(l?16:r?17:15):l?10:r?11:0;
    }
    private void MediaChanged(string[] drives,bool removed)
    {
        bool Changed(string? root)=>root!=null && drives.Contains(root,StringComparer.OrdinalIgnoreCase);
        if(exportWindow!=null && Changed(exportWindow.PhysicalRoot))exportWindow.DiscChanged();
        if(Changed(current?.OpticalRoot) || pendingRoots.Any(Changed))
        {
            popup?.Close();
            Stop();items.Clear();index=-1;
            ArtworkState("",removed?"Disc removed":"Disc changed. Choose Open disc.");
            return;
        }
        // A disc can change while an unrelated file in the queue is playing.
        // Remove those stale paths without interrupting the file or reusing the disc MRL.
        if(items.RemoveAll(i=>Changed(i.OpticalRoot))>0)
        {
            popup?.Close();
            index=current==null?-1:items.IndexOf(current);
            header.Invalidate();
        }
    }
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==0x83){m.Result=0;return;}
        // The entire resize frame is client space. Don't let Windows draw a
        // second frame over it on WM_NCPAINT or activation changes.
        if(m.Msg==0x85 && WindowState!=FormWindowState.Minimized){m.Result=0;return;}
        if(m.Msg==0x86 && WindowState!=FormWindowState.Minimized)m.LParam=-1;
        if(ready && !closing)
        {
            if(m.Msg==0x84)
            {
                int edge=Edge(PointToClient(new Point(unchecked((int)m.LParam.ToInt64()))));
                if(edge!=0){m.Result=edge;return;}
            }
            if(m.Msg==0x20 && cursorHidden && Form.ActiveForm==this){SetCursor(0);m.Result=1;return;}
            if(m.Msg==0x219 && player!=null)
            {
                if(Discs.IsMediaChange(m.WParam,m.LParam,out var drives,out bool removed))MediaChanged(drives,removed);
                else if(m.WParam==0x8004)
                {
                    var attached=Discs.Drives();
                    var detached=items.Select(i=>i.OpticalRoot).OfType<string>()
                        .Except(attached,StringComparer.OrdinalIgnoreCase).ToArray();
                    if(detached.Length!=0)MediaChanged(detached,true);
                }
            }
            if(m.Msg==0x24 && m.LParam!=0)
            {
                base.WndProc(ref m);
                var screen=Screen.FromHandle(Handle);
                var b=screen.Bounds;var area=fullscreen?b:screen.WorkingArea;
                Marshal.WriteInt32(m.LParam,8,area.Width);Marshal.WriteInt32(m.LParam,12,area.Height);
                Marshal.WriteInt32(m.LParam,16,area.Left-b.Left);Marshal.WriteInt32(m.LParam,20,area.Top-b.Top);
                return;
            }
        }
        base.WndProc(ref m);
    }
    [DllImport("user32.dll")]private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")]private static extern bool IsChild(nint parent,nint child);
    [DllImport("user32.dll")]private static extern bool ReleaseCapture();
    [DllImport("user32.dll")]private static extern nint SendMessage(nint hwnd,int message,nint w,nint l);
    [DllImport("user32.dll")]private static extern nint SetCursor(nint cursor);
}

