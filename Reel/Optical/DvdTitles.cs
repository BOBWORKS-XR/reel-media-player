using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Reel.Optical;

// Optional metadata for an already-approved DVD source. Open only IFO files.
// Table definitions: https://dvd.sourceforge.net/dvdinfo/ifo.html
// Title order and initial program chain: VLC 3, modules/access/dvdread.c,
// DemuxTitles and DvdReadSetArea. Branching titles can change chains later.
internal static class DvdTitles
{
    private static int reading;

    // Call on the background probe path. Even a stalled OS file open must not
    // hold up playback indefinitely or accumulate more workers on repeated opens.
    public static long[] ReadDurations(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || Interlocked.Exchange(ref reading, 1) != 0)
            return [];

        using var timeout = new CancellationTokenSource();
        var token = timeout.Token;
        var work = Task.Run(async () =>
        {
            try { return await Inspect(root, token); }
            catch (Exception) { return Array.Empty<long>(); } // Optional, untrusted metadata.
            finally { Volatile.Write(ref reading, 0); }
        });
        // A timer callback can itself be delayed on a saturated worker pool.
        if (work.Wait(TimeSpan.FromSeconds(2))) return work.Result;
        timeout.Cancel();
        return [];
    }

    private static async Task<long[]> Inspect(string root, CancellationToken token)
    {
        string folder = Path.Combine(root, "VIDEO_TS");
        long remaining = 8 * 1024 * 1024;
        async Task<byte[]> ReadIfo(string name)
        {
            token.ThrowIfCancellationRequested();
            using var stream = new FileStream(Path.Combine(folder, name), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            long size = stream.Length;
            if (size is < 2048 or > 2097152 || size > remaining)
                throw new InvalidDataException();
            remaining -= size;
            byte[] data = new byte[(int)size];
            await stream.ReadExactlyAsync(data, token);
            return data;
        }

        var manager = await ReadIfo("VIDEO_TS.IFO");
        if (!manager.AsSpan().StartsWith("DVDVIDEO-VMG"u8)) return [];
        var titles = Table(manager, 0xc4).ToArray(); // TT_SRPT
        int count = Number(titles, 0);
        if (count is < 1 or > 99 || titles.Length < 8 + count * 12) return [];
        var durations = new long[count];
        var sets = new Dictionary<int, byte[]>();
        for (int i = 0; i < count; ++i)
        {
            int entry = 8 + i * 12;
            int set = titles[entry + 6], title = titles[entry + 7];
            if (set is < 1 or > 99 || title is < 1 or > 99) return [];
            if (!sets.TryGetValue(set, out var data))
            {
                data = await ReadIfo(FormattableString.Invariant($"VTS_{set:00}_0.IFO"));
                if (!data.AsSpan().StartsWith("DVDVIDEO-VTS"u8)) return [];
                sets.Add(set, data);
            }
            durations[i] = Duration(data, title);
        }
        return durations;
    }

    private static int Number(ReadOnlySpan<byte> data, int at) =>
        BinaryPrimitives.ReadUInt16BigEndian(data[at..]);

    private static int Offset(ReadOnlySpan<byte> data, int at) =>
        checked((int)BinaryPrimitives.ReadUInt32BigEndian(data[at..]));

    private static ReadOnlySpan<byte> Table(ReadOnlySpan<byte> file, int pointer)
    {
        int start = checked(Offset(file, pointer) * 2048);
        if (start == 0) throw new InvalidDataException();
        var table = file[start..];
        return table[..checked(Offset(table, 4) + 1)]; // Inclusive last byte.
    }

    private static long Duration(ReadOnlySpan<byte> file, int title)
    {
        var chapters = Table(file, 0xc8); // VTS_PTT_SRPT
        int titles = Number(chapters, 0);
        if (title > titles || titles > 99) throw new InvalidDataException();
        int first = Offset(chapters, 8 + (title - 1) * 4);
        if (first < 8 + titles * 4 || first > chapters.Length - 4)
            throw new InvalidDataException();
        int chain = Number(chapters, first);
        var chains = Table(file, 0xcc); // VTS_PGCI
        int count = Number(chains, 0);
        if (chain < 1 || chain > count) throw new InvalidDataException();
        int pgc = Offset(chains, 12 + (chain - 1) * 8);
        if (pgc < 8 + count * 8 || pgc > chains.Length - 236) throw new InvalidDataException();
        var time = chains.Slice(pgc + 4, 4);
        long seconds = Bcd(time[0], 99) * 3600 + Bcd(time[1], 59) * 60 + Bcd(time[2], 59);
        int frames = time[3] & 0x3f;
        int ms = (time[3] >> 6) switch
        {
            1 => Bcd(frames, 24) * 40,
            3 => Bcd(frames, 29) * 1001 / 30,
            _ => throw new InvalidDataException()
        };
        return seconds * 1000 + ms;
    }

    private static int Bcd(int raw, int limit)
    {
        int n = (raw >> 4) * 10 + (raw & 15);
        if ((raw & 15) > 9 || (raw >> 4) > 9 || n > limit) throw new InvalidDataException();
        return n;
    }
}
