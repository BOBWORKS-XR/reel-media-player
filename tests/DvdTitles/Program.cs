using System.Diagnostics;
using Reel.Optical;

if(args.Length!=1)throw new ArgumentException("Supply the local synthetic fixture scratch directory.");
var scratch=Path.GetFullPath(args[0]);
if(new DriveInfo(scratch).DriveType!=DriveType.Fixed ||
   File.ReadAllText(Path.Combine(scratch,"media","Broken.mp4")).Trim()!="Reel test fixture: deliberately invalid data.")
    throw new ArgumentException("Generate the silent fixtures on a local disk first.");
var src=Path.Combine(scratch,"media","DVD");
var target=Path.Combine(scratch,"ifo-test-"+Guid.NewGuid().ToString("N"));
var folder = Path.Combine(target, "VIDEO_TS");
Directory.CreateDirectory(folder);
var originals = Path.Combine(src, "VIDEO_TS");
string vmg = "VIDEO_TS.IFO", vts = "VTS_01_0.IFO";
static void Check(string caseName, string root, params long[] expected)
{
    var st = Stopwatch.StartNew();
    var actual = DvdTitles.ReadDurations(root);
    if(!actual.SequenceEqual(expected))
        throw new Exception($"{caseName} failed: [{string.Join(",", actual)}]");
    Console.WriteLine($"PASS {caseName} -> [{string.Join(",", actual)}] {st.ElapsedMilliseconds}ms");
}
void Set(string file, Action<byte[]> update)
{
    var bytes = File.ReadAllBytes(Path.Combine(originals, file));
    update(bytes);
    File.WriteAllBytes(Path.Combine(folder, file), bytes);
}
Check("DVD", src, 72000, 24000);
Check("empty input", "");
Check("missing folder", Path.Combine(folder, "missing"));
Set(vmg, bytes => { });
Set(vts, bytes => { });
Check("IFOs alone, no VOB", target, 72000, 24000);
Set(vmg, bytes => { bytes[0x80f] = 2; bytes[0x81b] = 1; });
Check("reversed title IDs", target, 24000, 72000);
Set(vmg, bytes => { bytes[0x81a] = 2; });
File.Copy(Path.Combine(originals, vts), Path.Combine(folder, "VTS_02_0.IFO"), true);
Check("two VTS files", target, 72000, 24000);
foreach (int index in new[] { 0, 0xc4, 0xc7, 0x800, 0x801, 0x804, 0x80e, 0x80f })
{
    Set(vmg, bytes => bytes[index] = 0xff);
    Check($"corrupt VMG 0x{index:x}", target);
}
Set(vmg, bytes => { });
foreach (int index in new[] { 0, 0xc8, 0xcc, 0x800, 0x804, 0x808, 0x810, 0x1004,
                              0x100c, 0x101c, 0x101d, 0x101e, 0x101f })
{
    Set(vts, bytes => bytes[index] = 0xff);
    Check($"corrupt VTS 0x{index:x}", target);
}
Set(vts, bytes => bytes[0x101f] = 0x64);
Check("PAL frame 24", target, 72960, 24000);
Set(vts, bytes => bytes[0x101f] = 0xe9);
Check("NTSC frame 29", target, 72967, 24000);
Set(vts, bytes => bytes[0x101f] = 0x65);
Check("invalid PAL frame", target);
File.WriteAllBytes(Path.Combine(folder, vts), [0,1,2]);
Check("truncated file", target);
using(var f = File.OpenWrite(Path.Combine(folder, vts))) f.SetLength(2097153);
Check("oversized file", target);
Set(vts, bytes => { });
using(var f = File.Open(Path.Combine(folder, vts), FileMode.Open, FileAccess.Read, FileShare.None))
    Check("locked file", target);
Check("after release", target, 72000, 24000);
using(var f = File.Open(Path.Combine(folder, vts), FileMode.Open, FileAccess.Read, FileShare.None))
    Console.WriteLine("PASS exclusive reopen after last call");
// Simulate a delayed worker in this isolated test process, with no external device.
ThreadPool.GetMaxThreads(out var max, out var maxIo);
ThreadPool.GetMinThreads(out var min, out var minIo);
if(ThreadPool.SetMinThreads(1, minIo) && ThreadPool.SetMaxThreads(1, maxIo))
{
    using var entered = new ManualResetEventSlim();
    var pending = Task.Run(() => { entered.Set(); Thread.Sleep(3400); });
    entered.Wait();
    var elapsed = Stopwatch.StartNew();
    var duration = DvdTitles.ReadDurations(src);
    elapsed.Stop();
    Console.WriteLine($"Delayed task: [{string.Join(",", duration)}] {elapsed.ElapsedMilliseconds}ms");
    pending.Wait();
    ThreadPool.SetMaxThreads(max, maxIo);
    ThreadPool.SetMinThreads(min, minIo);
    if(duration.Length != 0 || elapsed.ElapsedMilliseconds > 2600)
        throw new Exception("Stalled worker deadline was not respected");
    Console.WriteLine("PASS stalled worker deadline");
}
