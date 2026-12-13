using System.Runtime.InteropServices;
using Reel.Optical;

// dotnet run --project tests/Optical
// Synthetic folder metadata and Windows notifications. Never opens a physical drive.
int count = 0;
void Expect(bool condition, string name)
{
    if (!condition) throw new Exception($"FAILED {name}");
    Console.WriteLine($"PASS {++count}: {name}");
}

void Reject<T>(Action action, string test) where T : Exception
{
    try { action(); }
    catch (T) { Expect(true, test); return; }
    throw new Exception($"FAILED {test}, expected {typeof(T).Name}");
}

string workspace = Directory.CreateTempSubdirectory("Reel-Optical-").FullName;
try
{
    string dvd = Path.Combine(workspace, "50%20 #1 + café");
    string videoTs = Directory.CreateDirectory(Path.Combine(dvd, "VIDEO_TS")).FullName;
    string ifo = Path.Combine(videoTs, "VIDEO_TS.IFO");
    Reject<InvalidDataException>(() => Discs.Probe(videoTs), "Missing DVD metadata");
    File.WriteAllBytes(ifo, []);
    var dvdSource = Discs.Probe(dvd);
    Expect(!dvdSource.IsPhysical && dvdSource.Kind == DiscKind.Dvd, "DVD folder");
    Expect(Discs.Probe(videoTs + "\\").Root == dvd && Discs.Probe(ifo).Root == dvd, "DVD folder and index resolve to the root");
    Expect(dvdSource.Mrl.StartsWith("dvdsimple:///") && dvdSource.Mrl.EndsWith("50%2520%20%231%20%2B%20caf%C3%A9"), "DVD URI and exact path encoding");
    Expect(Discs.Mrl("bluray", @"G:\") == "bluray:///G:/", "Blu-ray drive URI");
    Expect(Discs.Mrl("dvdsimple", @"G:\") == "dvdsimple:///G:/", "DVD drive URI");
    Expect(Discs.Mrl("bluray", @"\\host\share\A#1") == "bluray://host/share/A%231", "UNC URI");

    string bd = Path.Combine(workspace, "BluRay");
    string bdmv = Directory.CreateDirectory(Path.Combine(bd, "BDMV")).FullName;
    string index = Path.Combine(bdmv, "index.bdmv");
    Reject<InvalidDataException>(() => Discs.Probe(bdmv), "Incomplete Blu-ray folder");
    File.WriteAllBytes(index, []);
    var bdSource = Discs.Probe(bd);
    Expect(bdSource.Kind == DiscKind.BluRay && bdSource.Options.SequenceEqual([":no-bluray-menu"]), "Blu-ray main-title option");
    Expect(Discs.Probe(index).Root == bd && Discs.Probe(bdmv).Root == bd, "BDMV folder and index resolve to the root");
    Expect(Discs.LooksLikeDiscFolder(bd) && Discs.LooksLikeDiscFolder(dvd) && !Discs.LooksLikeDiscFolder(workspace), "Open Folder classification");
    foreach (string marker in new[] { "AACS", "aacs2", "BDSVM" })
    {
        string indicator = Directory.CreateDirectory(Path.Combine(bd, marker)).FullName;
        var candidate = Discs.Probe(index);
        Expect(candidate.HasProtectionIndicators && candidate.Mrl == bdSource.Mrl && candidate.Warning == null,
            $"Empty {marker} directory leaves the title URI intact");
        string? original = Environment.GetEnvironmentVariable("LIBAACS_PATH");
        try
        {
            Environment.SetEnvironmentVariable("LIBAACS_PATH", "synthetic-override");
            var blocked = Discs.Probe(index);
            Expect(blocked.Mrl == "" && blocked.Warning != null, $"Decline external provider for {marker}");
        }
        finally { Environment.SetEnvironmentVariable("LIBAACS_PATH", original); }
        Directory.Delete(indicator);
    }
    Expect(!Discs.Probe(index).HasProtectionIndicators, "Probe never caches disc results");
    Reject<InvalidDataException>(() => Discs.Probe(workspace), "Reject ordinary folders");
    Reject<DirectoryNotFoundException>(() => Discs.Probe(Path.Combine(workspace, "missing")), "Missing folder");

    var audio = new DiscSource(@"X:\", DiscKind.AudioCd, "Test", "cdda:///X:/", [":cdda-track=1"], true, null) { AudioTrackCount = 3 };
    Expect(audio.ForAudioTrack(3).Options.Single() == ":cdda-track=3", "Audio CD track selection");
    Reject<ArgumentOutOfRangeException>(() => audio.ForAudioTrack(4), "Reject a nonexistent CD track");
    Reject<ArgumentOutOfRangeException>(() => audio.ForAudioTrack(0), "Reject zero CD track");
}
finally
{
    // The target is the unique directory returned by CreateTempSubdirectory.
    Directory.Delete(workspace, recursive: true);
}

Expect(Marshal.SizeOf<DvdCopyright.DvdReadStructure>() == 17 &&
    Marshal.OffsetOf<DvdCopyright.DvdReadStructure>("Format") == 8 &&
    Marshal.OffsetOf<DvdCopyright.DvdReadStructure>("LayerNumber") == 16 &&
    Marshal.SizeOf<DvdCopyright.CopyrightResponse>() == 8 &&
    Marshal.OffsetOf<DvdCopyright.CopyrightResponse>("CopyrightProtectionType") == 4, "Packed Windows DVD structures");

void Validate(byte type, ushort length = 6, uint bytes = 8) =>
    DvdCopyright.Validate(@"X:\", "test", new() { Length = length, CopyrightProtectionType = type }, bytes);
Validate(0);
Expect(true, "Unprotected DVD descriptor");
try { Validate(1); throw new Exception("Protected DVD unexpectedly accepted"); }
catch (ProtectedDvdException ex) { Expect(ex.ProtectionReported && ex.Root == @"X:\" && ex.Label == "test", "Protected DVD routed with metadata"); }
Reject<ProtectedDvdException>(() => Validate(2), "Unknown DVD protection type");
Reject<ProtectedDvdException>(() => Validate(0, 0), "Empty descriptor header");
Reject<ProtectedDvdException>(() => Validate(0, 6, 4), "Truncated descriptor");

// Synthetic GET CONFIGURATION, request type ONE. Columns are data length,
// reserved, profile, feature, flags, additional length and feature data.
void CheckFeature(string hex, bool? expected, string name) =>
    Expect(AacsFeature.Parse(Convert.FromHexString(hex.Replace(" ", ""))) == expected, name);
CheckFeature("0000000C 0000 0040 010D 01 04 00000000", true, "Current AACS feature on BD-ROM");
CheckFeature("0000000C 0000 0040 010D 00 04 00000000", false, "BD-ROM profile alone does not mean active AACS");
CheckFeature("0000000C 0000 0041 010D 01 04 00000000", true, "Changing the profile leaves Current intact");
CheckFeature("0000000C 0000 0040 010D 06 04 00000000", false, "Persistent and version bits do not set Current");
CheckFeature("00000010 0000 0040 010D 05 08 0000000000000000", true, "Current AACS with extended descriptor");
CheckFeature("", null, "Empty drive reply");
CheckFeature("00000004 0000 0040", null, "No feature returned");
CheckFeature("0000000C 0000 0040 010D 01", null, "Truncated feature header");
CheckFeature("0000000C 0000 0040 010D 01 04 000000", null, "Truncated feature body");
CheckFeature("0000000C 0000 0040 0D01 01 04 00000000", null, "Wrong feature byte order");
CheckFeature("00000008 0000 0040 010D 01 04 00000000", null, "Declared length excludes the body");
CheckFeature("00000010 0000 0040 010D 01 04 00000000", null, "Declared length exceeds the reply");
CheckFeature("FFFFFFFF 0000 0040 010D 01 04 00000000", null, "Unsigned length cannot wrap");
CheckFeature("0000000D 0000 0040 010D 01 05 0000000000", null, "Unaligned feature length");
CheckFeature("0000000C 0000 0040 010D 01 08 00000000", null, "Additional length exceeds returned data");

IntPtr message = Marshal.AllocHGlobal(20);
try
{
    Marshal.WriteInt32(message, 0, 20);
    Marshal.WriteInt32(message, 4, 2);
    Marshal.WriteInt32(message, 12, (1 << 6) | (1 << 25));
    Marshal.WriteInt16(message, 16, 1);
    Expect(Discs.IsMediaChange(0x8000, message, out var roots, out bool removed) &&
        roots.SequenceEqual([@"G:\", @"Z:\"]) && !removed, "Multiple media arrival bits");
    Expect(Discs.IsMediaChange(0x8004, message, out _, out removed) && removed, "Media removal");
    Expect(!Discs.IsMediaChange(0x8000, 0, out _, out _) &&
           !Discs.IsMediaChange(0x0007, message, out _, out _), "Ignore unrelated messages");
    Marshal.WriteInt16(message, 16, 0);
    Expect(!Discs.IsMediaChange(0x8004, message, out _, out _), "Ignore non-media notifications");
    Marshal.WriteInt16(message, 16, 1);
    Marshal.WriteInt32(message, 0, 12);
    Expect(!Discs.IsMediaChange(0x8004, message, out _, out _), "Reject short notifications");
}
finally { Marshal.FreeHGlobal(message); }
Console.WriteLine($"{count} checks passed");
