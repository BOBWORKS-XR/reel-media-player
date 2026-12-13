using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Reel;

internal enum Symbol
{
    None, Disc, Files, Folder, Queue, Help, Minimize, Maximize, Restore, Close, Play, Pause, Stop, Next,
    Previous, Back, Forward, Sound, Muted, Captions, Chapters, Audio, Full, ExitFull, Note, More, Alert
}

internal static class Ui
{
    internal static readonly Color Ink=Color.FromArgb(17,19,25), Bar=Color.FromArgb(21,23,30),
        Hover=Color.FromArgb(43,46,56), Bright=Color.FromArgb(247,248,251), Muted=Color.FromArgb(174,180,194),
        Accent=Color.FromArgb(255,136,99), Edge=Color.FromArgb(57,61,73);

    internal static int U(this Control c, float n) => (int)Math.Round(n*c.DeviceDpi/96f);
    internal static Font Font(float size, bool strong=false) =>
        new(strong ? "Segoe UI Semibold":"Segoe UI",size,FontStyle.Regular,GraphicsUnit.Point);
    internal static void Text(Graphics g,string value,Rectangle bounds,Color color,float size=10,bool strong=false,
        TextFormatFlags align=TextFormatFlags.Left)
    {
        if(bounds.Width<=0 || bounds.Height<=0) return;
        using var font=Font(size,strong);
        TextRenderer.DrawText(g,value,font,bounds,color,TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|
            TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|align);
    }
    internal static void Box(Graphics g,Rectangle bounds,int r,Color fill,Color? edge=null)
    {
        using var outline=new GraphicsPath();
        outline.AddRoundedRectangle(new Rectangle(bounds.X,bounds.Y,bounds.Width-1,bounds.Height-1),new Size(r,r));
        using var brush=new SolidBrush(fill);
        g.FillPath(brush,outline);
        if(edge.HasValue) { using var pen=new Pen(edge.Value);g.DrawPath(pen,outline); }
    }

    // Icons are drawn in a 24-unit square so they stay crisp on high-DPI displays.
    internal static void Icon(Graphics g,Symbol icon,float x,float y,float size,Color color)
    {
        var save=g.Save();
        g.TranslateTransform(x-size*.5f,y-size*.5f);
        g.ScaleTransform(size/24f,size/24f);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var p=new Pen(color,1.8f) { StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round };
        using var b=new SolidBrush(color);
        void L(params float[] points) => g.DrawLines(p,Points(points));
        void F(params float[] points) => g.FillPolygon(b,Points(points));
        static PointF[] Points(float[] p) => Enumerable.Range(0,p.Length/2).Select(i=>new PointF(p[i*2],p[i*2+1])).ToArray();
        void Rectangle(float left,float top,float width,float height,float r=2) =>
            g.DrawRoundedRectangle(p,new RectangleF(left,top,width,height),new SizeF(r,r));
        switch(icon)
        {
            case Symbol.Disc:
                g.DrawEllipse(p,2,2,20,20);g.DrawEllipse(p,9,9,6,6);
                g.DrawArc(p,5,5,14,14,190,53);g.DrawArc(p,5,5,14,14,10,53);break;
            case Symbol.Files:
                Rectangle(2,4,20,16); F(10,8,16,12,10,16);break;
            case Symbol.Folder:
                L(2,9,2,5,3,4,9,4,12,7,20,7,21,8,21,10);
                L(2,8,2,19,3,20,20,20,22,10,6,10,3,19);break;
            case Symbol.Queue:
                L(3,5,21,5);L(3,11,14,11);L(3,17,11,17);F(16,13,22,17,16,21);break;
            case Symbol.Help:
                Rectangle(1,5,22,14);
                for(int row=0;row<2;row++)for(int col=0;col<5;col++)g.FillEllipse(b,4+col*3.5f,8+row*3.2f,1.8f,1.8f);
                L(8,16,16,16);break;
            case Symbol.Minimize:p.Width=1.4f;L(5,12,19,12);break;
            case Symbol.Maximize:p.Width=1.4f;g.DrawRectangle(p,5,5,14,14);break;
            case Symbol.Restore:p.Width=1.4f;L(8,8,8,4,20,4,20,16,16,16);g.DrawRectangle(p,4,8,12,12);break;
            case Symbol.Close:p.Width=1.5f;L(5,5,19,19);L(5,19,19,5);break;
            case Symbol.Play: F(6,2,22,12,6,22);break;
            case Symbol.Pause: g.FillRectangle(b,5,3,5,18);g.FillRectangle(b,14,3,5,18);break;
            case Symbol.Stop:g.FillRoundedRectangle(b,new RectangleF(4,4,16,16),new SizeF(2,2));break;
            case Symbol.Previous: case Symbol.Next:
                if(icon==Symbol.Previous){g.TranslateTransform(24,0);g.ScaleTransform(-1,1);}
                F(4,4,16,12,4,20);p.Width=2.6f;L(19,5,19,19);break;
            case Symbol.Back: case Symbol.Forward:
                var flip=g.Save();
                if(icon==Symbol.Forward){g.TranslateTransform(24,0);g.ScaleTransform(-1,1);}
                p.Width=1.7f;g.DrawArc(p,3,4,18,18,-125,318);L(7,1,6,5.6f,10.5f,6.6f);
                g.Restore(flip);
                using(var font=new Font("Segoe UI",8.6f,FontStyle.Bold,GraphicsUnit.Pixel))
                using(var fmt=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
                {
                    g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                    g.DrawString("30",font,b,new RectangleF(0,1.5f,24,23),fmt);
                }
                break;
            case Symbol.Sound:case Symbol.Muted:
                L(2,9,6,9,12,4,12,20,6,15,2,15,2,9);
                if(icon==Symbol.Sound){g.DrawArc(p,10,7,7,10,-55,110);g.DrawArc(p,9,3,12,18,-52,104);}
                else {L(16,9,22,15);L(16,15,22,9);}break;
            case Symbol.Captions:
                Rectangle(2,4,20,16,3);g.DrawArc(p,5.5f,9,5,6,50,260);g.DrawArc(p,13.5f,9,5,6,50,260);break;
            case Symbol.Audio:
                L(3,10,3,14);L(7.5f,6,7.5f,18);L(12,3,12,21);L(16.5f,8,16.5f,16);L(21,10,21,14);break;
            case Symbol.Chapters:
                for(int i=0;i<3;i++){g.FillEllipse(b,2,4+i*6,3,3);L(9,5.5f+i*6,21,5.5f+i*6);}break;
            case Symbol.Full:case Symbol.ExitFull:
                for(int i=0;i<4;i++){
                    if(icon==Symbol.Full)L(9,3,3,3,3,9);else L(3,9,9,9,9,3);
                    g.TranslateTransform(24,0);g.RotateTransform(90);
                }
                break;
            case Symbol.Note:
                L(8,17,8,6,20,3,20,14);g.FillEllipse(b,1,15,8,6);g.FillEllipse(b,13,12,8,6);break;
            case Symbol.More:
                for(int i=0;i<3;i++)g.FillEllipse(b,3+i*7,10,4,4);break;
            case Symbol.Alert:
                g.DrawEllipse(p,2,2,20,20);L(12,7,12,13);g.FillEllipse(b,11,16,2,2);break;
        }
        g.Restore(save);
    }
}

