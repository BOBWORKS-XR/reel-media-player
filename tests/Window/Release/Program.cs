// Launch the uninstrumented published binary and inspect only its own window.
// Run under Isolated.ps1 on the non-input test desktop, with generated media.
// Fourth argument "setup" opts in to a real first-run download in a fresh ZIP extraction.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Drawing.Imaging;
using System.Security.Cryptography;

internal static class Check
{
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct Startup
    {
        public int size;
        public string reserved,desktop,title;
        public int x,y,w,h,cols,rows,attrs,flags;
        public short show,reserved2;
        public nint bytes,input,output,error;
    }
    private struct Info { public nint proc,thread; public uint id,tid; }
    private delegate bool Callback(nint h,nint param);
    [DllImport("kernel32.dll")]private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")]private static extern nint GetThreadDesktop(uint id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern bool GetUserObjectInformation(nint h,int index,StringBuilder buffer,int bytes,out int need);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool CreateProcess(string app,StringBuilder cmd,nint a,nint b,bool inherit,uint flags,nint env,string dir,ref Startup si,out Info pi);
    [DllImport("kernel32.dll")]private static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll")]private static extern bool GetExitCodeProcess(nint process,out uint result);
    [DllImport("user32.dll")]private static extern bool EnumWindows(Callback callback,nint data);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")]private static extern bool GetWindowRect(nint hwnd,out Rect r);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")]private static extern bool PrintWindow(nint hwnd,nint dc,uint flags);
    [DllImport("user32.dll")]private static extern bool PostMessage(nint hwnd,uint msg,nint w,nint l);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowText(nint hwnd,StringBuilder title,int size);
    private struct Rect{public int Left,Top,Right,Bottom;}
    private static readonly Stopwatch Watch=Stopwatch.StartNew();
    private static string dest="";
    private static nint window;
    private static void Log(string text)=>File.AppendAllText(Path.Combine(dest,"release.log"),$"{Watch.Elapsed.TotalSeconds,6:0.000} {text}\r\n");
    private static string Title(nint h){var b=new StringBuilder(512);GetWindowText(h,b,b.Capacity);return b.ToString();}
    private static List<nint> Windows(uint id)
    {
        var list=new List<nint>();
        EnumWindows((h,_)=>{GetWindowThreadProcessId(h,out uint pid); if(pid==id && IsWindowVisible(h))list.Add(h);return true;},0);
        return list;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetClassName(nint hwnd,StringBuilder title,int size);
    private static nint[] WindowList(uint pid,string phase)
    {
        var list=Windows(pid);
        foreach(var h in list)
        {
            var c=new StringBuilder(240);GetClassName(h,c,c.Capacity);GetWindowRect(h,out var r);
            Log($"{phase} {h} class={c} title={Title(h)} at {r.Left},{r.Top} {r.Right-r.Left}x{r.Bottom-r.Top}");
        }
        return list.ToArray();
    }
    private static void Press(Keys k){PostMessage(window,0x100,(int)k,1);PostMessage(window,0x101,(int)k,0);}
    private static Bitmap Capture()
    {
        GetWindowRect(window,out var r);
        var b=new Bitmap(r.Right-r.Left,r.Bottom-r.Top);
        using var g=Graphics.FromImage(b);
        var dc=g.GetHdc();bool ok=PrintWindow(window,dc,2);g.ReleaseHdc(dc);
        if(!ok)throw new Exception("DWM capture failed");
        return b;
    }
    private static byte[] Center(string name="")
    {
        using var b=Capture();
        if(name!="")b.Save(Path.Combine(dest,name+".png"),ImageFormat.Png);
        using var clip=b.Clone(new Rectangle(b.Width/4,b.Height/4,b.Width/2,b.Height/2),PixelFormat.Format32bppArgb);
        using var stream=new MemoryStream();
        clip.Save(stream,ImageFormat.Bmp);
        return SHA256.HashData(stream.ToArray());
    }
    private static void Require(bool result,string name)
    {
        if(!result)throw new Exception(name);
        Log("PASS "+name);
    }
    private static void VerifySetup(Process process,uint pid,string folder)
    {
        while(window==0 && Watch.Elapsed.TotalSeconds<15 && !process.HasExited)
        {
            window=Windows(pid).SingleOrDefault(h=>Title(h)=="Set up playback — Reel");
            if(window==0)Thread.Sleep(40);
        }
        Require(window!=0,"first launch shows Reel playback setup");
        using(var setup=Capture())setup.Save(Path.Combine(dest,"setup.png"),ImageFormat.Png);
        Press(Keys.Enter);
        bool started=false;
        var idle=Stopwatch.StartNew();
        while(!process.HasExited && IsWindowVisible(window) && Watch.Elapsed.TotalSeconds<210)
        {
            if(Directory.EnumerateDirectories(folder,".reel-setup-*").Any())
            {
                if(!started)Log("Download staging started after Enter");
                started=true;
                idle.Restart();
            }
            if(idle.Elapsed.TotalSeconds>10)break;
            Thread.Sleep(125);
        }
        Require(!process.HasExited && !IsWindowVisible(window),"setup completed without closing the application");
        window=0;
        string[] required=["LibVLCSharp.dll","libaacs.dll","libgcrypt-20.dll","libgpg-error-0.dll",
            "libvlc/win-x64/libvlc.dll","libvlc/win-x64/libvlccore.dll",
            "libvlc/win-x64/plugins/codec/libavcodec_plugin.dll",
            "libvlc/win-x64/plugins/access/libdvdread_plugin.dll",
            "libvlc/win-x64/plugins/demux/libts_plugin.dll",
            "libvlc/win-x64/plugins/access/liblibbluray_plugin.dll"];
        Require(required.All(name=>File.Exists(Path.Combine(folder,name))),"playback libraries installed");
        Require(!Directory.EnumerateDirectories(folder,".reel-setup-*").Any(),"setup staging cleaned up");
    }
    private static void SkipOptionalDatabase(Process process,uint pid,string profile)
    {
        var wait=Stopwatch.StartNew();
        while(window==0 && wait.Elapsed.TotalSeconds<12 && !process.HasExited)
        {
            window=Windows(pid).SingleOrDefault(h=>Title(h)=="Disc database — Reel");
            if(window==0)Thread.Sleep(40);
        }
        Require(window!=0,"full build asks for optional disc consent");
        Thread.Sleep(150);
        using(var consent=Capture())consent.Save(Path.Combine(dest,"database.png"),ImageFormat.Png);
        string folder=Path.Combine(profile,"AppData","Local","Reel","FindVUK");
        Require(!Directory.Exists(folder),"no database install before acceptance");
        Press(Keys.Escape);
        while(IsWindowVisible(window) && wait.Elapsed.TotalSeconds<15)Thread.Sleep(50);
        Require(!IsWindowVisible(window) && File.Exists(Path.Combine(folder,"preferences.json")) &&
            !Directory.EnumerateFiles(folder,"*.cfg").Any(),"skipping database saves only the choice");
        window=0;
    }

    [STAThread]private static int Main(string[] args)
    {
        string exe=args[0],root=args[1];dest=args[2];
        Directory.CreateDirectory(dest);
        try
        {
            ApplicationConfiguration.Initialize();
            var d=new StringBuilder(512);
            GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,d,d.Capacity*2,out _);
            Require(d.ToString().StartsWith("Reel-Test-",StringComparison.Ordinal),"private desktop");
            Require(Path.GetFileName(exe)=="Reel.exe" && File.ReadAllText(Path.Combine(root,"Broken.mp4")).Trim()=="Reel test fixture: deliberately invalid data.","generated media only");
            bool setup=args.Length==4 && args[3]=="setup";
            string folder=Path.GetDirectoryName(exe)!;
            if(setup)
            {
                string reader=Path.Combine(folder,"Reel.TitleReader.dll");
                string source=Path.Combine(folder,"Licenses","libbluray-1.5.0.tar.xz");
                Require(!Directory.EnumerateFiles(folder,"*.dll").Any(f=>!f.Equals(reader,StringComparison.OrdinalIgnoreCase))
                    && !Directory.Exists(Path.Combine(folder,"libvlc")),"first launch starts without downloaded playback packages");
                static string Hash(string file) { using var stream=File.OpenRead(file);return Convert.ToHexString(SHA256.HashData(stream)); }
                if(File.Exists(reader) || File.Exists(source))
                    Require(Hash(reader)=="3EDA78AE7207E879FF6957B26514402DBE16445B9E09EAF3863570DA8A5D83ED" &&
                        Hash(source)=="F676408E91A5D321ABF8B8D4DFDAE36205C297DAB5C54C3EC519639025F474A2",
                        "verified title reader and matching source included together");
            }
            // Only the child player sees these fresh known folders. Do not use
            // or change preferences from the Windows profile running the tests.
            string profile=Path.Combine(dest,"test-profile");
            Require(!Directory.Exists(profile),"new profile for the published player");
            foreach(var section in new[]{"Roaming","Local"})Directory.CreateDirectory(Path.Combine(profile,"AppData",section));
            Environment.SetEnvironmentVariable("USERPROFILE",profile);
            Environment.SetEnvironmentVariable("APPDATA",Path.Combine(profile,"AppData","Roaming"));
            Environment.SetEnvironmentVariable("LOCALAPPDATA",Path.Combine(profile,"AppData","Local"));
            var si=new Startup{size=Marshal.SizeOf<Startup>(),desktop=d.ToString()};
            var cmd=new StringBuilder($"\"{exe}\" \"{Path.Combine(root,"Chapters.mkv")}\"");
            if(!CreateProcess(exe,cmd,0,0,false,0x08000000,0,Path.GetDirectoryName(exe)!,ref si,out var pi))
                throw new System.ComponentModel.Win32Exception();
            CloseHandle(pi.thread);
            using var p=Process.GetProcessById((int)pi.id);
            try
            {
                if(setup)VerifySetup(p,pi.id,folder);
                if(File.Exists(Path.Combine(folder,"Reel.TitleReader.dll")))SkipOptionalDatabase(p,pi.id,profile);
                double start=Watch.Elapsed.TotalSeconds;
                while(window==0 && Watch.Elapsed.TotalSeconds<start+15 && !p.HasExited)
                {
                    window=Windows(pi.id).FirstOrDefault(h=>Title(h).Contains("Chapters.mkv"));
                    Thread.Sleep(35);
                }
                Require(window!=0,"published program opened the file from its command line");
                bool video=false;
                while(Watch.Elapsed.TotalSeconds<start+26 && !p.HasExited)
                {
                    using var b=Capture();
                    var pixel=b.GetPixel(b.Width/2,b.Height/2);
                    if(pixel.R>185 && pixel.G>100 && pixel.B<230 && pixel.R>pixel.B+20){video=true;break;}
                    Thread.Sleep(140);
                }
                Require(video,"colored pixels in the fixture's sky");
                Thread.Sleep(250);
                var a=Center();Thread.Sleep(810);
                var b2=Center("playing");
                Require(!a.SequenceEqual(b2),"different frames");
                var prior=WindowList(pi.id,"playing");
                Press(Keys.Space);Thread.Sleep(600);
                var paused=Center("paused");Thread.Sleep(800);
                Require(Center().SequenceEqual(paused),"frame held on Space");
                var held=WindowList(pi.id,"paused");
                Require(held.Contains(window)&&held.Except(prior).Count()==0,"no additional window during pause");
                Require(held.Count(h=>GetWindowRect(h,out var r) && r.Right>r.Left && r.Bottom>r.Top)==1,"one nonempty window during pause");
                Press(Keys.Space);Thread.Sleep(860);
                Require(!Center().SequenceEqual(paused),"video resumes");
                Press(Keys.F);Thread.Sleep(450);
                using(var b=Capture())
                {
                    Require(b.Size==Screen.FromHandle(window).Bounds.Size,"full screen matches monitor");
                    b.Save(Path.Combine(dest,"fullscreen.png"),ImageFormat.Png);
                    // The generated scene has a purple sky and violet water on a 16:9 screen.
                    if(b.Width*9==b.Height*16)
                    {
                        var sky=b.GetPixel(b.Width/2,4);
                        var water=b.GetPixel(b.Width/2,b.Height-24);
                        Require(sky.B>55 && sky.B>sky.R+15,"picture at top edge without header");
                        Require(water.B>55 && water.B>water.G+15,"picture at bottom without controls");
                    }
                }
                Press(Keys.Escape);Thread.Sleep(350);
                using(var b=Capture())Require(b.Size!=Screen.FromHandle(window).Bounds.Size,"window restored");
                PostMessage(window,0x10,0,0);Require(p.WaitForExit(5500)&&GetExitCodeProcess(pi.proc,out uint code)&&code==0,"exit during playback");
                using(File.Open(Path.Combine(root,"Chapters.mkv"),FileMode.Open,FileAccess.Read,FileShare.None))Log("PASS file handle released");
            }
            finally
            {
                CloseHandle(pi.proc);
                if(!p.HasExited)
                {
                    if(window!=0){using(var b=Capture())b.Save(Path.Combine(dest,"failure.png"));PostMessage(window,0x10,0,0);}
                    if(!p.WaitForExit(2200))p.Kill();
                }
            }
            return 0;
        }
        catch(Exception ex){Log("FAIL "+ex);return 1;}
    }
}

