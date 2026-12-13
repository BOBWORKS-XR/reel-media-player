using LibVLCSharp.Shared;

if(args.Length!=1)throw new ArgumentException("Supply the local published Reel folder.");
string root=Path.GetFullPath(args[0]);
string vlc=Path.Combine(root,"libvlc","win-x64");
if(!File.Exists(Path.Combine(root,"Reel.exe"))||!File.Exists(Path.Combine(vlc,"libvlc.dll")))
    throw new DirectoryNotFoundException("Expected a complete local Reel build.");
// Ignore process-level overrides only inside this short-lived build helper.
Environment.SetEnvironmentVariable("VLC_PLUGIN_PATH",null);
Core.Initialize(vlc);
using(var v=new LibVLC("--ignore-config","--reset-plugins-cache","--no-interact","--no-metadata-network-access"))
    Console.WriteLine(v.Version);
var cache=new FileInfo(Path.Combine(vlc,"plugins","plugins.dat"));
if(!cache.Exists||cache.Length==0)throw new IOException("No plugin cache generated");
Console.WriteLine($"Indexed {cache.Length:N0} bytes of plugin metadata.");

