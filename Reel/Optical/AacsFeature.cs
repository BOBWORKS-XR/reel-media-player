using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Reel.Optical;

// Advisory only. A drive can report the AACS feature as inactive and still
// deliver a playable title. Unknown or truncated answers are not failures.
internal static class AacsFeature
{
    private const ushort Feature = 0x010d;

    internal static bool? Parse(ReadOnlySpan<byte> reply)
    {
        // GET_CONFIGURATION_HEADER.DataLength excludes the length field.
        // RT_ONE returns one FEATURE_HEADER and at least four AACS bytes.
        if (reply.Length < 16 || BinaryPrimitives.ReadUInt16BigEndian(reply[8..]) != Feature) return null;
        uint length = BinaryPrimitives.ReadUInt32BigEndian(reply);
        int extra = reply[11];
        if (extra < 4 || extra % 4 != 0 || length != 8 + extra || length > reply.Length - 4) return null;
        return (reply[10] & 1) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Configuration
    {
        public uint Feature, RequestType;
        public nint Reserved1, Reserved2;
    }

    internal static bool? Current(string root)
    {
        if (root.Length != 3 || !char.IsAsciiLetter(root[0]) || root[1..] != @":\") return null;
        // ntddcdrm.h, ntddmmc.h. Shared read, no session or media change.
        using var drive = CreateFileW(@"\\.\" + root[..2], 0x80000000, 3, 0, 3, 0, 0);
        if (drive.IsInvalid) return null;
        var request = new Configuration { Feature = Feature, RequestType = 2 };
        var reply = new byte[268];
        if (!DeviceIoControl(drive, 0x24058, in request, (uint)Marshal.SizeOf<Configuration>(),
            reply, (uint)reply.Length, out uint size, 0) || size > reply.Length) return null;
        return Parse(reply.AsSpan(0, (int)size));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint controlCode, in Configuration request,
        uint inputSize, [Out] byte[] reply, uint capacity, out uint bytes, nint overlapped);
}
