using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace FluentYTDL.Core.Processing;

/// <summary>
/// Fingerprints the parts of an MP4 that must survive tagging and that ffprobe does not fully show: decoder setup,
/// HDR, Dolby Vision and VR atoms, and the amount of media data. Tags are not included.
/// </summary>
internal static class Mp4ProtectedAtoms
{
    private const int MaxDepth = 16;
    private const long MaxProtectedAtomBytes = 16 * 1024 * 1024;

    private static readonly HashSet<string> Containers = ["moov", "trak", "mdia", "minf", "stbl", "udta", "sv3d", "proj"];
    private static readonly HashSet<string> VideoEntries = ["avc1", "avc3", "hvc1", "hev1", "dvh1", "dvhe", "av01", "vp09", "encv"];
    private static readonly HashSet<string> AudioEntries = ["mp4a", "Opus", "fLaC", "ac-3", "ec-3", "enca"];

    // "sv3d" is walked into; its children are covered through "proj" and the atoms below.
    private static readonly HashSet<string> Protected =
    [
        "uuid", "st3d", "svhd", "prhd", "equi", "cbmp", "mshp", "colr", "mdcv", "clli", "SA3D", "chan",
        "avcC", "hvcC", "av1C", "vpcC", "dvcC", "dvvC", "dvwC", "pasp", "clap",
    ];

    public static IReadOnlyList<string> Read(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Read(stream);
    }

    /// <exception cref="InvalidDataException">The file is cut off, or built in a way this check does not know.</exception>
    public static IReadOnlyList<string> Read(Stream stream)
    {
        List<string> found = [];
        long mediaBytes = 0;
        Visit(0, stream.Length, 0);
        found.Add($"mdat:{mediaBytes}");
        return found;

        void Visit(long start, long end, int depth)
        {
            if (depth > MaxDepth)
            {
                throw new InvalidDataException("mp4_structure");
            }

            Span<byte> header = stackalloc byte[8];
            for (long offset = start; offset < end;)
            {
                if (end - offset < 8)
                {
                    throw new InvalidDataException("mp4_structure");
                }

                stream.Position = offset;
                stream.ReadExactly(header);
                long size = BinaryPrimitives.ReadUInt32BigEndian(header);
                string kind = Encoding.Latin1.GetString(header[4..]);
                int headerSize = 8;
                if (size == 1)
                {
                    if (end - offset < 16)
                    {
                        throw new InvalidDataException("mp4_structure");
                    }

                    stream.ReadExactly(header);
                    size = BinaryPrimitives.ReadInt64BigEndian(header);
                    headerSize = 16;
                }
                else if (size == 0)
                {
                    size = end - offset;
                }

                if (size < headerSize || size > end - offset)
                {
                    throw new InvalidDataException("mp4_structure");
                }

                long body = offset + headerSize;
                long stop = offset + size;
                if (kind == "mdat")
                {
                    mediaBytes += stop - body;
                }
                else if (Protected.Contains(kind))
                {
                    if (size > MaxProtectedAtomBytes)
                    {
                        throw new InvalidDataException("mp4_structure");
                    }

                    byte[] content = new byte[stop - body];
                    stream.Position = body;
                    stream.ReadExactly(content);
                    found.Add($"{kind}:{Convert.ToHexString(SHA256.HashData(content))}");
                }
                else if (Containers.Contains(kind))
                {
                    Visit(body, stop, depth + 1);
                }
                else if (kind == "stsd")
                {
                    Visit(body + 8, stop, depth + 1);
                }
                else if (VideoEntries.Contains(kind))
                {
                    Visit(body + 78, stop, depth + 1);
                }
                else if (AudioEntries.Contains(kind) && stop - body >= 28)
                {
                    stream.Position = body + 8;
                    stream.ReadExactly(header[..2]);
                    int skip = BinaryPrimitives.ReadUInt16BigEndian(header) switch
                    {
                        0 => 28,
                        1 => 44,
                        2 => 64,
                        _ => throw new InvalidDataException("mp4_structure"),
                    };
                    Visit(body + skip, stop, depth + 1);
                }

                offset = stop;
            }
        }
    }
}
