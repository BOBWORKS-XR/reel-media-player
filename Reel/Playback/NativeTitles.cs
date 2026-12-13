using System;
using System.Runtime.InteropServices;

namespace Reel.Playback;

internal static class NativeTitles
{
    private const string Library = "Reel.TitleReader.dll";

    // BLURAY_DISC_INFO is owned by libbluray. Read only the four status
    // fields, never the disc ID, name or other provider data. These are the
    // offsetof values from the pinned 1.5.0 x64 header (sizeof = 200).
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern nint bd_get_disc_info(nint disc);

    internal static AacsStatus Protection(nint disc)
    {
        nint info = bd_get_disc_info(disc);
        if (info == 0 || Marshal.ReadByte(info,174) != 1) return default;
        return new(true, Marshal.ReadByte(info,175) == 1, Marshal.ReadByte(info,176) == 1,
            Marshal.ReadInt32(info,180));
    }

    internal readonly record struct AacsStatus(bool Detected, bool Loaded, bool Handled, int Code)
    {
        // An unsuccessful reader initialization is a hint, not a playback
        // veto. A drive or provider can still supply usable video.
        internal string? Hint(bool server)
        {
            if (!Detected || Handled) return null;
            // Discs.FailureMessage only forwards trusted "Reel " messages.
            if (!Loaded) return "Reel could not load the AACS reader. Check that the complete Reel folder is available.";
            if (server) return "Reel could not open this AACS-protected title with the optional playback server.";
            // Stock libaacs 0.12.0, src/libaacs/aacs.h. A missing configuration
            // does not establish which version of AACS is on the disc.
            return Code switch
            {
                -2 => "Reel found no usable AACS configuration (-2). Check Media → Disc database.",
                -10 => "Reel does not support this disc’s AACS version with the current configuration (-10).",
                -6 or -7 => "Reel could not complete AACS communication with the drive. Check its connection and close other disc players.",
                -1 => "Reel could not read the disc's AACS protection information.",
                _ => $"Reel could not open this protected title (AACS error {Code})."
            };
        }
    }

    // libbluray 1.5.0 bluray.h: BLURAY_TITLE_INFO and BLURAY_TITLE_CHAPTER.
    // The final chapter_name pointer is part of the array stride as of 1.5.0.
    [StructLayout(LayoutKind.Sequential)]
    private struct TitleInfo
    {
        public uint Index, Playlist;
        public ulong Duration;
        public uint ClipCount;
        public byte AngleCount;
        public uint ChapterCount, MarkCount;
        public nint Clips, Chapters, Marks;
        public byte MvcBaseViewRight, SdrConversionNotification;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Chapter
    {
        public uint Index;
        public ulong Start, Duration, ByteOffset;
        public uint Clip;
        public nint Name;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern nint bd_get_title_info(nint disc, uint index, uint angle);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern void bd_free_title_info(nint info);

    private static long Milliseconds(ulong ticks) => (long)(ticks / 90);

    internal static (Choice[] titles, Choice[] chapters) Describe(nint disc, int count, int selected)
    {
        if (disc == 0 || count <= 0) return ([], []);
        var titles = new Choice[count];
        Choice[] chapters = [];
        for (int i = 0; i < count; ++i)
        {
            nint ptr = bd_get_title_info(disc, (uint)i, 0);
            if (ptr == 0)
            {
                // Missing optional metadata must not renumber the remaining titles.
                titles[i] = new Choice(i, $"Title {i + 1}");
                continue;
            }
            try
            {
                var info = Marshal.PtrToStructure<TitleInfo>(ptr);
                titles[i] = new Choice(i, $"Title {i + 1}", Milliseconds(info.Duration));
                if (i != selected || info.Chapters == 0) continue;

                chapters = new Choice[checked((int)info.ChapterCount)];
                int stride = Marshal.SizeOf<Chapter>();
                for (int j = 0; j < chapters.Length; ++j)
                {
                    var chapter = Marshal.PtrToStructure<Chapter>(info.Chapters + checked(j * stride));
                    string? name = Marshal.PtrToStringUTF8(chapter.Name);
                    if (string.IsNullOrWhiteSpace(name)) name = $"Chapter {j + 1}";
                    // start is a 90 kHz timestamp, whereas offset is measured in bytes.
                    chapters[j] = new Choice(j, name, Milliseconds(chapter.Duration), Offset: Milliseconds(chapter.Start));
                }
            }
            finally { bd_free_title_info(ptr); }
        }
        return (titles, chapters);
    }
}
