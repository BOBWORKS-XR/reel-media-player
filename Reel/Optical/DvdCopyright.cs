using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Reel.Optical;

/// <summary>Route this disc only to an authorized DVD player, including when
/// the drive did not supply a valid copyright descriptor.</summary>
public sealed class ProtectedDvdException(string root, string label, bool reported, string message)
    : IOException(message)
{
    public string Root { get; } = root;
    public string Label { get; } = label;
    public bool ProtectionReported { get; } = reported;
}

internal static class DvdCopyright
{
    // Windows SDK ntddcdvd.h, devioctl.h. IOCTL_DVD_READ_STRUCTURE with
    // FILE_DEVICE_DVD = 0x33, FILE_READ_ACCESS, function 0x450, METHOD_BUFFERED.
    private const uint ReadStructure = (0x33u << 16) | (1u << 14) | (0x450u << 2);
    private const uint GenericRead = 0x80000000, ShareReadWrite = 3, OpenExisting = 3;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct DvdReadStructure
    {
        public long BlockByteOffset;
        public uint Format;
        public uint SessionId;
        public byte LayerNumber;
    }

    // DVD_DESCRIPTOR_HEADER followed by DVD_COPYRIGHT_DESCRIPTOR.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct CopyrightResponse
    {
        public ushort Length;
        public ushort HeaderReserved;
        public byte CopyrightProtectionType;
        public byte RegionManagementInformation;
        public ushort Reserved;
    }

    public static void RequireClear(string root, string label)
    {
        // Called only for a user-selected optical root. Read-only and fully
        // shared. Never start a session, request keys or change region settings.
        using SafeFileHandle handle = CreateFileW(@"\\.\" + root[..2], GenericRead,
            ShareReadWrite, 0, OpenExisting, 0, 0);
        if (handle.IsInvalid) throw Unavailable(root, label, Marshal.GetLastWin32Error());

        var request = new DvdReadStructure { Format = 1, LayerNumber = 0 }; // DvdCopyrightDescriptor
        if (!DeviceIoControl(handle, ReadStructure, in request, (uint)Marshal.SizeOf<DvdReadStructure>(),
            out CopyrightResponse result, (uint)Marshal.SizeOf<CopyrightResponse>(), out uint bytes, 0))
            throw Unavailable(root, label, Marshal.GetLastWin32Error());
        Validate(root, label, result, bytes);
    }

    internal static void Validate(string root, string label, CopyrightResponse result, uint bytes)
    {
        // Length excludes the two-byte length field. The Windows class driver
        // returns the field in host byte order. Reject short/unknown responses.
        if (bytes != Marshal.SizeOf<CopyrightResponse>() || result.Length != bytes - sizeof(ushort))
            throw Unavailable(root, label, null);
        if (result.CopyrightProtectionType == 1)
            throw new ProtectedDvdException(root, label, true, "This DVD reports copy protection. A licensed DVD player is required.");
        if (result.CopyrightProtectionType != 0)
            throw Unavailable(root, label, null);
    }

    private static ProtectedDvdException Unavailable(string root, string label, int? code) =>
        new(root, label, false, "Cannot verify DVD protection" +
            (code.HasValue ? $" (Windows error {code})" : "") + ". Use a compatible licensed DVD player.");

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint controlCode,
        in DvdReadStructure input, uint inputSize, out CopyrightResponse output, uint outputSize,
        out uint bytesReturned, nint overlapped);
}
