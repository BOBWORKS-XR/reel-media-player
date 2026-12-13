# Run a generated-media test in a private, non-input Win32 desktop. Never switch desktops.
param([Parameter(Mandatory)][string]$Executable, [string[]]$Arguments=@(),[int]$TimeoutSeconds=120)
$ErrorActionPreference='Stop'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Text;
public static class IsolatedPlayerTest
{
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct Startup {
        public int size;
        public string reserved,desktop,title;
        public int x,y,w,h,cols,rows,attrs,flags;
        public short show,reserved2;
        public IntPtr bytes,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo { public IntPtr proc,thread; public uint id,tid; }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr CreateDesktop(string name,string device,IntPtr mode,uint flags,uint access,IntPtr attributes);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desk);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcess(string app,StringBuilder cmd,IntPtr a,IntPtr b,bool inherit,uint flags,IntPtr env,
                                    string dir,ref Startup si,out ProcessInfo pi);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr obj,uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h,out uint code);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h,uint result);
    public static int Run(string app,string args,int timeout) {
        string id="Reel-Test-"+Guid.NewGuid().ToString("N");
        IntPtr desk=CreateDesktop(id,null,IntPtr.Zero,0,0x0002|0x0040|0x0080|0x0001,IntPtr.Zero);
        if(desk==IntPtr.Zero) throw new Win32Exception();
        try {
            var si=new Startup{size=Marshal.SizeOf(typeof(Startup)),desktop=id};
            var cmd=new StringBuilder("\""+app+"\" "+args);
            ProcessInfo pi;
            if(!CreateProcess(app,cmd,IntPtr.Zero,IntPtr.Zero,false,0x08000000,IntPtr.Zero,
                              System.IO.Path.GetDirectoryName(app),ref si,out pi))throw new Win32Exception();
            CloseHandle(pi.thread);
            try {
                if(WaitForSingleObject(pi.proc,(uint)timeout*1000)!=0) {
                    TerminateProcess(pi.proc,124);
                    throw new TimeoutException("Test exceeded its time limit.");
                }
                uint code;
                if(!GetExitCodeProcess(pi.proc,out code))throw new Win32Exception();
                return (int)code;
            } finally {CloseHandle(pi.proc);}
        } finally {CloseDesktop(desk);}
    }
}
'@
$exe=(Resolve-Path -LiteralPath $Executable).Path
if([IO.Path]::GetFileName($exe) -notin 'Reel.exe','Reel.Check.exe'){throw "Expected Reel or its test runner."}
$argsText=($Arguments | ForEach-Object { if($_.Contains('"')){throw 'Invalid argument'}; '"'+$_.TrimEnd('\')+'"' }) -join ' '
$rc=[IsolatedPlayerTest]::Run($exe,$argsText,$TimeoutSeconds)
if ($rc -ne 0){throw "Reel test returned $rc"}

