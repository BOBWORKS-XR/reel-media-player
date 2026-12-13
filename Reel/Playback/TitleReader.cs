using System;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;

namespace Reel.Playback;

// LibVLCSharp 3 exposes the short title list but omits durations and menu flags.
// The full list is a public libvlc 3 API (include/vlc/libvlc_media_player.h).
internal static class TitleReader
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeTitle
    {
        public long Duration;
        public IntPtr Name;
        public uint Flags;
    }

    [DllImport("libvlc.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int libvlc_media_player_get_full_title_descriptions(IntPtr player, out IntPtr list);

    [DllImport("libvlc.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void libvlc_title_descriptions_release(IntPtr list, uint count);

    public static Choice[] Read(MediaPlayer player)
    {
        var count = libvlc_media_player_get_full_title_descriptions(player.NativeReference, out var list);
        if (count < 0 || list == IntPtr.Zero) return [];
        try
        {
            var result = new Choice[count];
            for (int i = 0; i < count; ++i)
            {
                var ptr = Marshal.ReadIntPtr(list, checked(i * IntPtr.Size));
                var title = Marshal.PtrToStructure<NativeTitle>(ptr);
                bool menu = (title.Flags & 1u) != 0;
                string? name = Marshal.PtrToStringUTF8(title.Name);
                if (string.IsNullOrWhiteSpace(name)) name = menu ? "Menu" : $"Title {i + 1}";
                result[i] = new Choice(i, name, title.Duration, menu);
            }
            return result;
        }
        finally { libvlc_title_descriptions_release(list, (uint)count); }
    }
}
