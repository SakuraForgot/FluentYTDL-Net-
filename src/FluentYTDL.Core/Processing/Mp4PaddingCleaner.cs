using System.Buffers.Binary;

namespace FluentYTDL.Core.Processing;

/// <summary>
/// Zeroes the unused padding in an MP4/M4A. AtomicParsley fills it with leftovers of its own memory,
/// which include full local paths. Sizes and positions stay the same, so playback is not affected.
/// </summary>
public static class Mp4PaddingCleaner
{
    private const int HeaderSize = 8;
    private const int LargeHeaderSize = 16;

    public static void Clear(string mp4Path)
    {
        using var file = new FileStream(mp4Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        ClearRange(file, 0, file.Length);
    }

    private static void ClearRange(FileStream file, long start, long end)
    {
        Span<byte> header = stackalloc byte[LargeHeaderSize];
        while (end - start >= HeaderSize)
        {
            int available = (int)Math.Min(LargeHeaderSize, end - start);
            file.Position = start;
            file.ReadExactly(header[..available]);

            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            int bodyOffset = HeaderSize;
            if (size == 1 && available == LargeHeaderSize)
            {
                size = BinaryPrimitives.ReadInt64BigEndian(header[HeaderSize..]);
                bodyOffset = LargeHeaderSize;
            }
            else if (size == 0)
            {
                size = end - start;
            }

            // A box that does not fit means the file is damaged; leave the rest untouched.
            if (size < bodyOffset || size > end - start)
            {
                return;
            }

            ReadOnlySpan<byte> type = header.Slice(4, 4);
            long bodyStart = start + bodyOffset;
            long boxEnd = start + size;
            if (type.SequenceEqual("free"u8) || type.SequenceEqual("skip"u8))
            {
                WriteZeros(file, bodyStart, boxEnd - bodyStart);
            }
            else if (type.SequenceEqual("moov"u8) || type.SequenceEqual("trak"u8) || type.SequenceEqual("udta"u8))
            {
                ClearRange(file, bodyStart, boxEnd);
            }
            else if (type.SequenceEqual("meta"u8))
            {
                // ISO files put four version bytes before the children; QuickTime files do not.
                bool startsWithChild = available == LargeHeaderSize && header.Slice(12, 4).SequenceEqual("hdlr"u8);
                ClearRange(file, startsWithChild ? bodyStart : bodyStart + 4, boxEnd);
            }

            start = boxEnd;
        }
    }

    private static void WriteZeros(FileStream file, long start, long count)
    {
        byte[] zeros = new byte[Math.Min(count, 81920)];
        file.Position = start;
        while (count > 0)
        {
            int chunk = (int)Math.Min(count, zeros.Length);
            file.Write(zeros, 0, chunk);
            count -= chunk;
        }
    }
}
