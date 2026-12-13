using System.Drawing.Drawing2D;
using System.Reflection;
using System.ComponentModel;

namespace Reel;

internal enum Face { Plain, Menu, Action, Primary, Transport, BigPlay, Caption }

internal sealed class Command : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Symbol Glyph { get; set; }
    internal Face Style { get; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string Hint { get; set; }="";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Selected { get; set; }
    private bool hot,down;
    public Command(Symbol glyph, string label, Face style, Action handler)
    {
        Glyph=glyph;Style=style;Text=label;
        AccessibleName=label;AccessibleRole=AccessibleRole.PushButton;
        SetStyle(ControlStyles.SupportsTransparentBackColor|ControlStyles.Selectable|ControlStyles.ResizeRedraw,true);
        DoubleBuffered=true;BackColor=Color.Transparent;
        TabStop=true;
        Click+=(_,_)=>handler();
        Cursor=style==Face.Caption?Cursors.Default:Cursors.Hand;
    }
    protected override void OnMouseEnter(EventArgs e){hot=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hot=down=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnMouseDown(MouseEventArgs e){down=e.Button==MouseButtons.Left; Invalidate();base.OnMouseDown(e);}
    protected override void OnMouseUp(MouseEventArgs e){down=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if(e.KeyCode==Keys.Enter){OnClick(EventArgs.Empty);e.Handled=true;}
        else base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e){Invalidate();base.OnGotFocus(e);}
    protected override void OnLostFocus(EventArgs e){Invalidate();base.OnLostFocus(e);}

    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        int d(float v)=>this.U(v);
        var color=Selected?Ui.Accent:Ui.Bright;
        if(!Enabled) color=Color.FromArgb(110,115,128);
        var box=ClientRectangle;
        if(Style is Face.Action or Face.Primary)
        {
            bool main=Style==Face.Primary;
            if(main)color=Ui.Ink;
            Ui.Box(g,box,d(9),main ? (hot?Color.FromArgb(255,161,123):Ui.Accent)
                    : Color.FromArgb(210,hot?Ui.Hover:Ui.Bar),main?null:Color.FromArgb(100,166,176,194));
            Ui.Icon(g,Glyph,d(28),Height/2,d(22),color);
            Ui.Text(g,Text,new Rectangle(d(52),0,Width-d(140),Height),color,11.5f,true);
            Ui.Text(g,Hint,new Rectangle(Width-d(105),0,d(86),Height),main?Color.FromArgb(81,41,33):Ui.Muted,9.3f,
                false,TextFormatFlags.Right);
        }
        else if(Style==Face.BigPlay)
        {
            using var brush=new SolidBrush(down?Color.FromArgb(238,115,80):hot?Color.FromArgb(255,165,124):Ui.Accent);
            g.FillEllipse(brush,1,1,Width-2,Height-2);
            Ui.Icon(g,Glyph,Width/2,Height/2,d(24),Ui.Ink);
        }
        else
        {
            if(hot && Enabled)
            {
                if(Style==Face.Caption)
                    g.Clear(Glyph==Symbol.Close?Color.FromArgb(202,48,55):Ui.Hover);
                else Ui.Box(g,box,d(6),down?Ui.Edge:Ui.Hover);
            }
            if(Style==Face.Menu)
                Ui.Text(g,Text,box,hot?Ui.Bright:Color.FromArgb(209,211,219),10,false,TextFormatFlags.HorizontalCenter);
            else
                Ui.Icon(g,Glyph,Width/2,Height/2,d(Style==Face.Caption?16:Glyph is Symbol.Back or Symbol.Forward?25:21),color);
        }
        if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(box,-3,-3),Ui.Bright,Ui.Bar);
    }
}

internal sealed class Rail : Control
{
    private bool dragging,hover;
    private double fraction;
    private double cursor;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal double Fraction
    {
        get=>fraction;
        set { var v=Math.Clamp(value,0,1); if(v!=fraction) {fraction=v;Invalidate();} }
    }
    internal bool Dragging=>dragging;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool IsTimeline { get; init; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal double[] Marks { get; set; }=[];
    internal Action<double>? Commit,Preview;
    internal Action? LeavePreview;
    internal Rail()
    {
        DoubleBuffered=true;TabStop=false;Cursor=Cursors.Hand;BackColor=Ui.Bar;
        AccessibleRole=AccessibleRole.Slider;
        SetStyle(ControlStyles.Selectable,false);
    }
    private int MarginX=>this.U(7);
    private double At(int x)=>Math.Clamp((double)(x-MarginX)/Math.Max(1,Width-2*MarginX),0,1);
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if(e.Button!=MouseButtons.Left || !Enabled)return;
        dragging=Capture=true;cursor=At(e.X);Preview?.Invoke(cursor);
        if(!IsTimeline)Commit?.Invoke(cursor);Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        hover=true;cursor=At(e.X);
        if(dragging && !IsTimeline)Commit?.Invoke(cursor);
        if(IsTimeline)Preview?.Invoke(cursor);
        Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if(!dragging||e.Button!=MouseButtons.Left)return;
        double v=At(e.X);dragging=Capture=false;Fraction=v;Commit?.Invoke(v);LeavePreview?.Invoke();
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if(!Capture && dragging){dragging=false;LeavePreview?.Invoke();Invalidate();}
        base.OnMouseCaptureChanged(e);
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        hover=false;if(!dragging)LeavePreview?.Invoke();Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        int start=MarginX, len=Width-2*start,y=Height/2,r=this.U((hover||dragging)?6:IsTimeline?4:5);
        var x=start+(int)(len*(dragging?cursor:Fraction));
        using var p=new Pen(Color.FromArgb(66,70,82),this.U(IsTimeline && (hover||dragging)?5:4))
            {StartCap=LineCap.Round,EndCap=LineCap.Round};
        g.DrawLine(p,start,y,start+len,y);
        if(Enabled && IsTimeline && hover){p.Color=Color.FromArgb(117,122,136);g.DrawLine(p,start,y,start+(int)(len*cursor),y);}
        p.Color=IsTimeline?Ui.Accent:Ui.Bright;
        if(x>start)g.DrawLine(p,start,y,x,y);
        using var dark=new SolidBrush(BackColor);
        foreach(var m in Marks)if(m>0 && m<1)g.FillRectangle(dark,start+(int)(len*m),y-this.U(4),this.U(2),this.U(8));
        using var brush=new SolidBrush(p.Color);
        if(Enabled)g.FillEllipse(brush,x-r,y-r,r*2,r*2);
    }
}

internal class EdgePanel : Panel
{
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==0x84 && FindForm() is MainWindow w &&
           w.Edge(w.PointToClient(new Point(unchecked((int)m.LParam.ToInt64()))))!=0)
        {m.Result=-1;return;}
        base.WndProc(ref m);
    }
}

internal sealed class Strip : EdgePanel
{
    internal Strip(){DoubleBuffered=true;BackColor=Ui.Bar;SetStyle(ControlStyles.ResizeRedraw,true);}
}

internal sealed class Artwork : EdgePanel
{
    private readonly Image landscape;
    private readonly Stream stream;
    internal string Title="",Detail="";
    internal Symbol Emblem;
    internal Artwork()
    {
        DoubleBuffered=true;BackColor=Ui.Ink;SetStyle(ControlStyles.ResizeRedraw,true);
        stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Reel.Art.Dusk.jpg")!;
        landscape=Image.FromStream(stream);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){landscape.Dispose();stream.Dispose();}
        base.Dispose(disposing);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if(Width==0 || Height==0)return;
        var g=e.Graphics;
        double scale=Math.Max((double)Width/landscape.Width,(double)Height/landscape.Height);
        int w=(int)Math.Ceiling(landscape.Width*scale),h=(int)Math.Ceiling(landscape.Height*scale);
        g.InterpolationMode=InterpolationMode.Bilinear;
        g.DrawImage(landscape,new Rectangle((int)((Width-w)*.62),(Height-h)/2,w,h));
        if(Title.Length>0)
        {
            using var shade=new SolidBrush(Color.FromArgb(155,Ui.Ink));
            g.FillRectangle(shade,ClientRectangle);
        }
    }
    internal int StartX=>Math.Max(this.U(34),Width/12);
    internal int ActionsTop=>Math.Max(this.U(8),(Height-this.U(206))/2);
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g=e.Graphics;int d(float v)=>this.U(v);
        if(Title.Length==0)
        {
            Ui.Text(g,Detail,new Rectangle(StartX,ActionsTop+d(179),d(277),d(28)),
                Color.FromArgb(204,210,220),10,false,TextFormatFlags.HorizontalCenter);
        }
        else
        {
            int y=Height/2-d(82);
            Ui.Icon(g,Emblem,Width/2,y+d(20),d(39),Ui.Accent);
            Ui.Text(g,Title,new Rectangle(d(32),y+d(46),Width-d(64),d(48)),Ui.Bright,18,true,TextFormatFlags.HorizontalCenter);
            using var font=Ui.Font(11);
            int w=Math.Min(Width-d(80),d(540));
            TextRenderer.DrawText(g,Detail,font,new Rectangle((Width-w)/2,y+d(100),w,d(79)),Color.FromArgb(222,224,230),
                TextFormatFlags.NoPrefix|TextFormatFlags.HorizontalCenter|TextFormatFlags.WordBreak);
        }
    }
}

