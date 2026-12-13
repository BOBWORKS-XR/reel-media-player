using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Reel.Playback;

// bd_register_file is scoped to the loaded libbluray DLL, not one title. Only
// use in the isolated reader with exclusive ownership, before bd_open until
// after bd_close. bd_open_files would discard the optical device path.
internal static class DiscIo
{
    private const int ReadAhead = 256 * 1024;
    private const uint NoBuffering = 0x20000000;
    private const int InvalidParameter = 87, UnexpectedEof = 38;
    private static readonly object Gate = new();
    private static Registration? current;
    internal static int Opened, Forwarded, Closed, Failures, LastError, SectorSize;
    // Reads counts physical read requests. Bytes counts bytes delivered to the reader.
    internal static long Reads, Bytes;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint OpenFn(nint path, nint mode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void CloseFn(nint file);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate long SeekFn(nint file, long offset, int origin);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate long TellFn(nint file);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate long IoFn(nint file, nint data, long size);
    // Keep every callback rooted for the lifetime of the process. C callbacks
    // must not allow managed exceptions to cross the native boundary.
    private static readonly OpenFn OpenCallback = Open;
    private static readonly CloseFn CloseCallback = Close;
    private static readonly SeekFn SeekCallback = Seek;
    private static readonly TellFn TellCallback = Tell;
    private static readonly IoFn ReadCallback = Read;
    private static readonly IoFn RejectWrite = (_, _, _) => -1;
    [DllImport("Reel.TitleReader.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern nint bd_register_file(nint fn);

    private sealed class Registration(string folder, nint original) : IDisposable
    {
        public readonly string Folder = folder;
        public readonly OpenFn Original = Marshal.GetDelegateForFunctionPointer<OpenFn>(original);
        public void Dispose()
        {
            lock (Gate)
            {
                if (current != this) return;
                bd_register_file(original);
                current = null;
            }
        }
    }

    public static IDisposable? Install(string root)
    {
        if (!OperatingSystem.IsWindows() || IntPtr.Size != 8 || string.IsNullOrWhiteSpace(root)
            || !Path.IsPathFullyQualified(root)) return null;
        string folder = Path.GetFullPath(Path.Combine(root, "BDMV", "STREAM"));
        if (!char.IsAsciiLetter(folder[0]) || folder[1] != ':') return null;
        lock (Gate)
        {
            if (current != null) return null;
            nint original;
            try { original = bd_register_file(Marshal.GetFunctionPointerForDelegate(OpenCallback)); }
            catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException)
            { return null; }
            try
            {
                Opened = Forwarded = Closed = Failures = LastError = SectorSize = 0;
                Reads = Bytes = 0;
                return current = new Registration(folder, original);
            }
            catch { bd_register_file(original); throw; }
        }
    }

    private static int Fail(int error)
    {
        Interlocked.Exchange(ref LastError, error);
        Interlocked.Increment(ref Failures);
        return -1;
    }

    private static bool IsStream(string? name, string folder)
    {
        if (string.IsNullOrEmpty(name) || !Path.IsPathFullyQualified(name) ||
            !name.EndsWith(".m2ts", StringComparison.OrdinalIgnoreCase) ||
            name.AsSpan(2).Contains(':')) return false;
        string full = Path.GetFullPath(name);
        if (!string.Equals(Path.GetDirectoryName(full), folder, StringComparison.OrdinalIgnoreCase)) return false;
        // Never redirect a junction or symbolic link outside the selected disc.
        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        return (File.GetAttributes(full) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
    }

    private static nint Open(nint path, nint mode)
    {
        try
        {
            Registration? owner;
            lock (Gate) owner = current;
            if (owner == null) return 0;
            string? name = Marshal.PtrToStringUTF8(path);
            if (Marshal.PtrToStringUTF8(mode) != "rb" || !IsStream(name, owner.Folder))
            {
                Interlocked.Increment(ref Forwarded);
                return owner.Original(path, mode);
            }
            return OpenStream(Path.GetFullPath(name!));
        }
        catch { Fail(-1); return 0; }
    }

    // src/file/filesystem.h BD_FILE_H: context, close, seek, tell, optional eof, read, write.
    private static nint OpenStream(string path)
    {
        // Shared, read-only OPEN_EXISTING. Read fresh data into one aligned
        // buffer per open clip without changing the Windows cache settings.
        SafeFileHandle handle = CreateFileW(path, 0x80000000, 7, 0, 3, NoBuffering, 0);
        GCHandle context = default;
        nint file = 0;
        bool attached = false;
        try
        {
            if (handle.IsInvalid || !GetFileSizeEx(handle, out long length) ||
                !GetDiskFreeSpaceW(Path.GetPathRoot(path)!, out _, out uint sector, out _, out _))
            { Fail(Marshal.GetLastWin32Error()); return 0; }
            uint alignment = Math.Max(sector, (uint)Environment.SystemPageSize);
            if (GetFileInformationByHandleEx(handle, 16, out Storage storage, (uint)Marshal.SizeOf<Storage>()))
            {
                if (storage.Logical != 0) sector = storage.Logical;
                alignment = Math.Max(Math.Max(alignment, sector), Math.Max(storage.Atomic, storage.Performance));
            }
            if (sector == 0 || (sector & (sector - 1)) != 0 || alignment > ReadAhead ||
                (alignment & (alignment - 1)) != 0)
            { Fail(InvalidParameter); return 0; }
            SectorSize = (int)sector;
            var state = new StreamState(handle, length, (int)sector, (int)alignment);
            context = GCHandle.Alloc(state);
            nint[] table = [GCHandle.ToIntPtr(context), Marshal.GetFunctionPointerForDelegate(CloseCallback),
                Marshal.GetFunctionPointerForDelegate(SeekCallback), Marshal.GetFunctionPointerForDelegate(TellCallback),
                0, Marshal.GetFunctionPointerForDelegate(ReadCallback), Marshal.GetFunctionPointerForDelegate(RejectWrite)];
            file = Marshal.AllocHGlobal(table.Length * IntPtr.Size);
            Marshal.Copy(table, 0, file, table.Length);
            attached = true;
            Interlocked.Increment(ref Opened);
            return file;
        }
        finally
        {
            if (!attached)
            {
                handle.Dispose();
                if (context.IsAllocated) context.Free();
                if (file != 0) Marshal.FreeHGlobal(file);
            }
        }
    }

    private sealed class StreamState
    {
        public readonly SafeFileHandle Handle;
        public readonly long Length;
        public readonly int Sector, Start;
        public readonly byte[] Buffer;
        public readonly nint Address;
        public long Position, BufferOffset;
        public int Valid;
        public StreamState(SafeFileHandle handle, long length, int sector, int alignment)
        {
            Handle = handle;
            Length = length;
            Sector = sector;
            Buffer = GC.AllocateArray<byte>(ReadAhead + alignment, pinned: true);
            nint raw = Marshal.UnsafeAddrOfPinnedArrayElement(Buffer, 0);
            Start = (int)(-raw.ToInt64() & (alignment - 1L));
            Address = raw + Start;
        }
    }

    private static StreamState State(nint file) =>
        (StreamState)GCHandle.FromIntPtr(Marshal.ReadIntPtr(file)).Target!;

    private static void Close(nint file)
    {
        try
        {
            var token = GCHandle.FromIntPtr(Marshal.ReadIntPtr(file));
            var state = (StreamState)token.Target!;
            state.Handle.Dispose();
            Array.Clear(state.Buffer);
            token.Free();
            Marshal.FreeHGlobal(file);
            Interlocked.Increment(ref Closed);
        }
        catch { Fail(-2); }
    }

    private static long Tell(nint file)
    {
        try { return State(file).Position; }
        catch { return Fail(-3); }
    }

    private static long Seek(nint file, long delta, int origin)
    {
        try
        {
            var s = State(file);
            long basis = origin switch { 0 => 0, 1 => s.Position, 2 => s.Length, _ => -1 };
            long at = checked(basis + delta);
            return basis < 0 || at < 0 ? -1 : s.Position = at;
        }
        catch { return Fail(-4); }
    }

    // Windows noncached reads require sector-aligned offsets and lengths.
    // libbluray requests 6144-byte units, including unaligned seeks on 4K media.
    private static bool Fill(StreamState s, long position)
    {
        s.Valid = 0; // A failed read must never expose an old buffer.
        s.BufferOffset = position - position % s.Sector;
        int available = (int)Math.Min(ReadAhead, s.Length - s.BufferOffset);
        int request = (available + s.Sector - 1) & -s.Sector;
        if (!SetFilePointerEx(s.Handle, s.BufferOffset, out _, 0) ||
            !ReadFile(s.Handle, s.Address, (uint)request, out uint got, 0))
        {
            Fail(Marshal.GetLastWin32Error());
            return false;
        }
        Interlocked.Increment(ref Reads);
        if (got < available || got > request)
        {
            Fail(UnexpectedEof);
            return false;
        }
        s.Valid = available;
        return true;
    }

    // libbluray _read_block assigns the signed callback result to size_t.
    // A read error must return zero, never a negative length.
    private static long Read(nint file, nint output, long size)
    {
        try
        {
            if (size == 0) return 0;
            // Match libbluray file_win32.c's exclusive BD_MAX_SSIZE bound.
            if (size < 0 || size == long.MaxValue || file == 0 || output == 0)
            {
                Fail(InvalidParameter);
                return 0;
            }
            var s = State(file);
            if (s.Position >= s.Length) return 0;
            long total = Math.Min(size, s.Length - s.Position);
            long done = 0;
            while (done < total)
            {
                long position = s.Position + done;
                if ((position < s.BufferOffset || position - s.BufferOffset >= s.Valid) &&
                    !Fill(s, position)) return 0;
                int at = (int)(position - s.BufferOffset);
                int take = (int)Math.Min(total - done, s.Valid - at);
                Marshal.Copy(s.Buffer, s.Start + at, output + checked((nint)done), take);
                done += take;
            }
            s.Position += done;
            Interlocked.Add(ref Bytes, done);
            return done;
        }
        catch { Fail(-5); return 0; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Storage
    { public uint Logical, Atomic, Performance, Effective, Flags, SectorOffset, PartitionOffset; }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string file, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern bool GetDiskFreeSpaceW(string root, out uint clusters, out uint sector, out uint free, out uint total);
    [DllImport("kernel32.dll", SetLastError=true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int info, out Storage data, uint length);
    [DllImport("kernel32.dll", SetLastError=true)]
    private static extern bool GetFileSizeEx(SafeFileHandle file, out long length);
    [DllImport("kernel32.dll", SetLastError=true)]
    private static extern bool SetFilePointerEx(SafeFileHandle file, long delta, out long at, int origin);
    [DllImport("kernel32.dll", SetLastError=true)]
    private static extern bool ReadFile(SafeFileHandle file, nint data, uint length, out uint read, nint overlapped);
}
