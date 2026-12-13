// Original landscape and application icon. Run with the path to Reel/Art as the argument.
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using static System.Math;
using System.Numerics;
using V = System.Numerics.Vector3;

const int W=2560,H=1350,sea=920;
const double sun=1774,sy=612;
var rand=new Random(471);
int Next(int low,int high)=>rand.Next(low,high);
double R()=>rand.NextDouble();
var noise=Enumerable.Range(0,512*512).Select(i=>R()).ToArray();
double Mix(double a,double b,double t)=>a+(b-a)*t;
double S(double t)=> t<=0 ? 0 : t>=1?1:t*t*(3-2*t);
double N(double x,double y){
    int i=(int)Floor(x),j=(int)Floor(y);
    double at(int u,int v)=>noise[(u&511)+((v&511)*512)];
    return Mix(Mix(at(i,j),at(i+1,j),S(x-i)),Mix(at(i,j+1),at(i+1,j+1),S(x-i)),S(y-j));
}
double F(double x,double y,int k=7){
    double t=0,a=.5;
    for(int i=0;i<k;i++){t+=a*(N(x,y)-.5);x=x*2.013+83;y=y*2.03+2;a*=.56;}
    return t;
}
V L(V a,V b,double t)=>V.Lerp(a,b,(float)Clamp(t,0,1));
int RGB(V c)=>unchecked((int)0xff000000) | ((int)Clamp(c.X,0,255)<<16) | ((int)Clamp(c.Y,0,255)<<8) | (int)Clamp(c.Z,0,255);
var frame=new V[W*H];
var skyline=new double[7,W];
var cuts=new int[][]{
[530,430,520,510,645,559,460,547,613,500,451,598,532,621,563,659,710,667,732,664,586,612,440,487,415,282,296],
[490,554,420,581,492,607,653,712,615,560,612,712,678,702,754,703,760,801,750,728,738,580,481,531,463,481,405],
[420,260,321,351,460,392,504,540,448,538,679,720,694,745,818,805,824,844,780,700,683,606,524,471,383,456,322],
[592,464,411,483,440,533,498,598,646,602,724,743,792,806,851,849,861,892,838,817,802,722,652,533,594,558,470],
[641,601,569,711,610,530,600,611,729,751,794,790,828,859,846,903,925,957,909,882,840,832,711,685,648,638,600],
[527,464,516,584,583,627,616,724,750,842,803,844,866,893,930,982,994,990,951,916,862,825,836,763,731,695,651],
[403,467,535,586,672,738,752,806,841,884,876,912,981,1011,1043,1080,1100,1130,1100,1010,944,911,883,851,787,780,731]
};
for(int k=0;k<7;k++){
    for(int x=0;x<W;x++){
        double t=x/100d;int i=(int)t;
        double jag=F(x*.014,37.7*k+9.2)*95+F(x*.055,18*k+99)*20;
        skyline[k,x]=Mix(cuts[k][i],cuts[k][i+1],t-i)+jag*(k<3 ? 1:.4);
    }
}
V[] distant=[new(204,123,107),new(146,89,101),new(98,68,93),new(64,53,79),new(36,43,64),new(19,31,47),new(12,21,34)];
Parallel.For(0,sea,y=>{
    for(int x=0;x<W;x++){
        double dx=Abs(x-sun),dy=y-sy,dist=Sqrt(dx*dx+dy*dy);
        double h=Clamp((double)y/sea,0,1);
        V c=L(new(13,25,48),new(83,76,108),S(h*1.7));
        c=L(c,new(230,110,97),S((h-.25)*2));
        c=L(c,new(255,201,125),S((h-.6)*2.9));
        c=L(c,new(255,140,80),.6*Exp(-dist/540));
        c+=new V(89,86,43)*(float)Exp(-dist*dist/140000);
        double m=F(x*.003,y*.018+8,7)+.4*F(x*.006,y*.075,5);
        var cloud=S((m-.055)*4)*S((y-50)/300d)*S((830-y)/200d);
        c=L(c,L(new(207,122,134),new(255,223,136),h),cloud*.62);
        c=L(c,new(255,241,182),S((136-dist)*.72));
        if(dist<145)c+=new V(36,13,30)*(float)Exp(-Abs(dist-131)/11);
        for(int k=0;k<7;k++){
            double d=y-skyline[k,x];if(d<0)continue;
            double f=S(d/(190-k*9));
            double lit=Exp(-dx*.0023);
            V b=distant[k];
            double shape=F((x+(x<sun ? 1:-1)*d*.43)*.012,y*.005+k,6);
            b=L(b,distant[Min(k+1,6)],.4*shape+.08);
            int i=Clamp(x+((x<sun)?15:-15),0,W-1);
            double shade=Clamp((skyline[k,i]-skyline[k,x])/38,0,1)*Max(0,1-d/160);
            if(k<4)b+=new V(70,34,22)*(float)(shade*.7+shape*.25);
            double fog=lit*(k<4 ? .8:.15);
            b=L(b,new(255,164,103),fog*(.74+.26*f));
            b+=new V(32,23,21)*(float)(f*(1-k/7.0));
            c=b;
        }
        frame[y*W+x]=c;
    }
});
for(int j=0;j<390;j++){
    int x=Next(40,W),y=Next(10,438);
    float v=(float)(Pow(R(),2)*(1-y/450d));
    for(int a=-2;a<=2;a++)for(int b=-2;b<=2;b++){
        if(x+a<W)frame[(y+b)*W+x+a]+=new V(166,169,193)*v*(float)Exp(-(a*a+b*b)*1.25);
    }
}
Parallel.For(sea,H,y=>{
    for(int x=0;x<W;x++){
        double t=y-sea;
        double ripple=F(x/(24+t*.07),y/(1.6+t*.003)+2,5);
        double dx=x-sun+ripple*220;
        int rx=Clamp(x+(int)(ripple*40),0,W-1),ry=Clamp((int)(sea-t*.86-Abs(ripple)*(70+t*.67)),0,sea-1);
        V c=L(frame[ry*W+rx],new V(32,43,69),.45+t/860);
        c=L(c,new V(245,141,100),.55*Exp(-dx*dx/210000));
        c+=new V(65,51,59)*(float)ripple;
        c=L(c,new V(255,207,120),Exp(-Abs(dx)/97)*(1-t/550)*Clamp(.9+ripple*6,0,2));
        frame[y*W+x]=c;
    }
});
void Pine(int x,int y,int size, V color){
    double tip=R()*3;
    for(int i=0;i<size;i++){
        int yy=y-size+i;if(yy<0||yy>=H)continue;
        int width=(int)((.14*i+1)*(.5+R()*.53)*(1+Sin(i*.41+tip)*.2));
        for(int j=-width;j<=width;j++){
            int xx=x+j;
            int y2=yy+(int)(Abs(j)*.41+R()*size*.02);
            if(xx<0||xx>=W||y2>=H)continue;
            frame[y2*W+xx]=color;
        }
    }
}
for(int k=4;k<=8;k++){
    for(int x=0;x<W;x++){
        double xx=x/(double)W;
        int y=k<7 ? (int)skyline[k,x] : (int)(H+144-Abs(x-sun)*.39+(k==8?152:0)+70*F(x*.003,k*27));
        if(k<7 && y>=sea) continue;
        int floor=k<7?sea+(k-4)*16+(int)(R()*3):H;
        V c=k<7?distant[k]: k==7?new(11,19,30):new(7,13,21);
        if(k<7)c=L(c,new V(255,164,103),.13*Exp(-Abs(x-sun)*.0023));
        for(int j=y;j<floor;j++)frame[j*W+x]=c;
        if(k<=6) for(int j=floor;j<Min(H,2*floor-y);j++){
            frame[j*W+x]=L(frame[j*W+x],c,.85-.65*(j-floor)/(floor-y)-R()*.13);
        }
        int height=(int)(Pow(2.2,k-4)*(4+R()*9)*(.45+.85*N(x*.016,k*11)));
        if(R() < 5d/height) Pine(x,y+height/6,height,c);
    }
}
for(int i=0;i<3;i++)Pine(2400+i*63,1335,Next(200,380),new V(7,13,21));
using var bmp=new Bitmap(W,H,PixelFormat.Format32bppArgb);
var data=bmp.LockBits(new Rectangle(0,0,W,H),ImageLockMode.WriteOnly,bmp.PixelFormat);
unsafe{
    for(int y=0;y<H;y++)for(int x=0;x<W;x++){
        double dx=x/(double)W;
        var c=L(frame[y*W+x],new V(8,15,24),.83*(1-S((dx-.02)*1.7)));
        c*= (float)(1-.19*S((y-1030d)/310));
        c+=new V((float)((R()+R()-1)*8));
        ((int*)data.Scan0)[y*W+x]=RGB(c);
    }
}
bmp.UnlockBits(data);
using(var g=Graphics.FromImage(bmp)){
    g.SmoothingMode=SmoothingMode.AntiAlias;
    using var pen=new Pen(Color.FromArgb(49,39,54),2.6f);
    foreach(var (x,y,w) in new[]{(1494,529,21),(1554,475,14),(1583,493,9),(1518,505,13),(1431,514,11)}){
        g.DrawBezier(pen,x-w,y-w/3,x-w/2,y-w/3,x-w/5,y,x,y+w/4);
        g.DrawBezier(pen,x,y+w/4,x,y,x+w/3,y-w/2,x+w,y-w/2);
    }
}
var dir=args[0];
Directory.CreateDirectory(dir);
using var ep=new EncoderParameters(1);
ep.Param[0]=new EncoderParameter(Encoder.Quality,95L);
bmp.Save(Path.Combine(dir,"Dusk.jpg"),ImageCodecInfo.GetImageEncoders().First(a=>a.MimeType=="image/jpeg"),ep);
using var small=new Bitmap(bmp,1080,570);
small.Save(Path.Combine(dir,"preview.png"));
var bits=new List<(int,byte[])>();
foreach(int size in new[]{16,24,32,48,64,96,128,256}){
    using var icon=new Bitmap(size,size);
    using var g=Graphics.FromImage(icon);
    g.ScaleTransform(size/64f,size/64f);
    g.SmoothingMode=SmoothingMode.AntiAlias;
    using var path=new GraphicsPath();
    path.AddEllipse(1,1,62,62);
    path.AddPolygon(new PointF[]{new(24,16),new(48,32),new(24,48)});
    using var gradient=new LinearGradientBrush(new Point(18,3),new Point(38,63),Color.FromArgb(255,163,103),Color.FromArgb(255,86,80));
    g.FillPath(gradient,path);
    using var stream=new MemoryStream();
    icon.Save(stream,ImageFormat.Png);
    bits.Add((size,stream.ToArray()));
}
using var bw=new BinaryWriter(File.Create(Path.Combine(dir,"Reel.ico")));
bw.Write((short)0); bw.Write((short)1); bw.Write((short)bits.Count);
int offset=6+bits.Count*16;
foreach(var (size,bytes) in bits){
    bw.Write((byte)size); bw.Write((byte)size); bw.Write((short)0); bw.Write((short)1); bw.Write((short)32);
    bw.Write(bytes.Length); bw.Write(offset);offset+=bytes.Length;
}
foreach(var (_,bytes) in bits)bw.Write(bytes);

