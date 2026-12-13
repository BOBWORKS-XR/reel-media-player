using System;
using System.Runtime.InteropServices;

namespace Reel.Playback;

internal static class NativeTitles
{
    private const string Library = "Reel.TitleReader.dll";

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
