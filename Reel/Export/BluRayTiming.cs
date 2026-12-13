using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Reel.Export;

// FFmpeg's bluray input reports transport streams. Their duration can be
// unknown and chapter marks belong to the selected playlist, not the clips.
internal sealed record BluRayTiming(double Seconds, int Chapters, string Metadata)
{
    private const int Clock = 45_000;
    internal static BluRayTiming Read(string path, int playlist)
    {
        if (playlist is < 0 or > 99999) throw Invalid();
        string file = Path.Combine(path, "BDMV", "PLAYLIST", playlist.ToString("D5", CultureInfo.InvariantCulture)+".mpls");
        if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) throw Invalid();
        using var stream = File.OpenRead(file);
        if (stream.Length is < 40 or > 16 * 1024 * 1024) throw Invalid();
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return Parse(bytes);
    }

    private static InvalidDataException Invalid() =>
        new("The selected Blu-ray playlist has incomplete or invalid timing information.");

    // See VideoLAN libbluray, bdnav/mpls_parse.c and bdnav/navigation.c.
    // Offsets and lengths are big-endian. Only entry marks define chapters.
    internal static BluRayTiming Parse(ReadOnlySpan<byte> data)
    {
        static int U16(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt16BigEndian(b);
        static uint U32(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt32BigEndian(b);
        static ReadOnlySpan<byte> Section(ReadOnlySpan<byte> data, uint offset)
        {
            if (offset < 40 || offset > data.Length-4) throw Invalid();
            var section = data[(int)offset..];
            uint size = U32(section);
            if (size > section.Length-4) throw Invalid();
            return section.Slice(4, (int)size);
        }

        if (data.Length < 40 || !data.StartsWith("MPLS"u8)) throw Invalid();
        uint listOffset = U32(data[8..]), marksOffset = U32(data[12..]);
        var list = Section(data, listOffset);
        var marks = Section(data, marksOffset);
        if (list.Length < 6 || marks.Length < 2 || listOffset + 4L + list.Length > marksOffset) throw Invalid();
        int count = U16(list[2..]);
        if (count == 0 || count > (list.Length-6)/22) throw Invalid();
        var clips = new (long Offset, long Start, long End)[count];
        long length = 0;
        list = list[6..];
        for (int i = 0; i < count; i++)
        {
            if (list.Length < 2) throw Invalid();
            int size = U16(list);
            if (size < 20 || size > list.Length-2) throw Invalid();
            var item = list.Slice(2, size);
            long start = U32(item[12..]), end = U32(item[16..]);
            if (end <= start) throw Invalid();
            clips[i] = (length, start, end);
            length += end-start;
            list = list[(size+2)..];
        }

        int markCount = U16(marks);
        if (markCount > (marks.Length-2)/14) throw Invalid();
        var starts = new SortedSet<long>();
        for (int i = 0; i < markCount; i++)
        {
            var mark = marks.Slice(2+i*14, 14);
            if (mark[1] != 1) continue;
            int clip = U16(mark[2..]);
            if (clip >= count) throw Invalid();
            var (offset, start, end) = clips[clip];
            long time = U32(mark[4..]);
            if (time < start || time > end) throw Invalid();
            long position = offset + time - start;
            if (position < length) starts.Add(position);
        }
        var metadata = new StringBuilder(";FFMETADATA1\n");
        var positions = starts.Append(length).ToArray();
        for (int i = 0; i < starts.Count; i++)
        {
            metadata.Append(CultureInfo.InvariantCulture,
                $"[CHAPTER]\nTIMEBASE=1/{Clock}\nSTART={positions[i]}\nEND={positions[i+1]}\ntitle=Chapter {i+1:D2}\n");
        }
        return new((double)length/Clock, starts.Count, metadata.ToString());
    }
}
