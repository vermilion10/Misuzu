using System.Buffers.Binary;
using System.Text;

namespace Misuzu.Server.Images;

public sealed record UnityTexture(int Width, int Height, int Format, byte[] Data)
{
    private const int TextureClass = 28;
    private const int ScriptClass = 114;
    private const int MaxUnpacked = 256 * 1024 * 1024;

    public static UnityTexture Read(byte[] bundle)
    {
        var files = Unpack(bundle);
        foreach (var file in files.Values.Where(f => f.Serialized))
        {
            if (ReadTexture(file.Data, files) is { } texture)
            {
                return texture;
            }
        }
        throw new InvalidDataException("the bundle has no texture");
    }

    private static Dictionary<string, (byte[] Data, bool Serialized)> Unpack(byte[] bundle)
    {
        var reader = new Reader(bundle, true);
        if (reader.Text() != "UnityFS")
        {
            throw new InvalidDataException("not a UnityFS bundle");
        }
        var format = reader.UInt32();
        reader.Text();
        reader.Text();
        reader.Int64();
        var packedInfo = reader.Int32();
        var infoSize = reader.Int32();
        var flags = reader.UInt32();
        if (format >= 7)
        {
            reader.Align(16);
        }
        var packed = (flags & 0x80) != 0 ? bundle.AsSpan(bundle.Length - packedInfo) : reader.Bytes(packedInfo);
        var info = new Reader(Decompress(packed, infoSize, flags & 0x3f), true);
        if ((flags & 0x200) != 0)
        {
            reader.Align(16);
        }
        info.Bytes(16);
        using var content = new MemoryStream();
        for (var count = info.Int32(); count > 0; count--)
        {
            var size = info.Int32();
            var packedSize = info.Int32();
            var kind = info.UInt16() & 0x3fu;
            content.Write(Decompress(reader.Bytes(packedSize), size, kind));
            if (content.Length > MaxUnpacked)
            {
                throw new InvalidDataException("the bundle is too large");
            }
        }
        var all = content.ToArray();
        var files = new Dictionary<string, (byte[], bool)>(StringComparer.Ordinal);
        for (var count = info.Int32(); count > 0; count--)
        {
            var offset = checked((int)info.Int64());
            var size = checked((int)info.Int64());
            var serialized = (info.UInt32() & 4) != 0;
            files[info.Text()] = (all.AsSpan(offset, size).ToArray(), serialized);
        }
        return files;
    }

    private static byte[] Decompress(ReadOnlySpan<byte> data, int size, uint kind)
    {
        return kind switch
        {
            0 => data.ToArray(),
            2 or 3 => Lz4(data, size),
            _ => throw new NotSupportedException($"bundle compression {kind}"),
        };
    }

    private static byte[] Lz4(ReadOnlySpan<byte> data, int size)
    {
        if (size is < 0 or > MaxUnpacked)
        {
            throw new InvalidDataException("the bundle is too large");
        }
        var output = new byte[size];
        int from = 0, to = 0;
        while (from < data.Length)
        {
            var token = data[from++];
            var literals = Length(data, token >> 4, ref from);
            data.Slice(from, literals).CopyTo(output.AsSpan(to));
            from += literals;
            to += literals;
            if (from >= data.Length)
            {
                break;
            }
            var distance = data[from] | data[from + 1] << 8;
            from += 2;
            for (var match = Length(data, token & 15, ref from) + 4; match > 0; match--, to++)
            {
                output[to] = output[to - distance];
            }
        }
        return to == size ? output : throw new InvalidDataException("the bundle is damaged");

        static int Length(ReadOnlySpan<byte> data, int length, ref int from)
        {
            if (length == 15)
            {
                byte more;
                do
                {
                    more = data[from++];
                    length += more;
                }
                while (more == 255);
            }
            return length;
        }
    }

    private static UnityTexture? ReadTexture(byte[] file, Dictionary<string, (byte[] Data, bool Serialized)> files)
    {
        var reader = new Reader(file, true);
        reader.Bytes(8);
        var version = reader.UInt32();
        long start = reader.UInt32();
        var bigEndian = reader.Bytes(4)[0] != 0;
        if (version < 19)
        {
            throw new NotSupportedException($"serialized file version {version}");
        }
        if (version >= 22)
        {
            reader.Bytes(12);
            start = reader.Int64();
            reader.Bytes(8);
        }
        reader = new Reader(file, bigEndian) { Position = reader.Position };
        reader.Text();
        reader.Int32();
        if (reader.Bytes(1)[0] == 0)
        {
            throw new NotSupportedException("the bundle does not describe its objects");
        }
        var types = new (int Class, List<Node> Nodes)[reader.Int32()];
        for (var i = 0; i < types.Length; i++)
        {
            var classId = reader.Int32();
            reader.Bytes(classId == ScriptClass ? 35 : 19);
            types[i] = (classId, ReadNodes(ref reader));
            if (version >= 21)
            {
                reader.Bytes(checked(4 * reader.Int32()));
            }
        }
        for (var count = reader.Int32(); count > 0; count--)
        {
            reader.Align(4);
            reader.Int64();
            var offset = version >= 22 ? reader.Int64() : reader.UInt32();
            var size = reader.Int32();
            var (classId, nodes) = types[reader.Int32()];
            if (classId == TextureClass)
            {
                return ReadTexture(new Reader(file.AsSpan(checked((int)(start + offset)), size), bigEndian), nodes, files);
            }
        }
        return null;
    }

    private static UnityTexture ReadTexture(Reader reader, List<Node> nodes, Dictionary<string, (byte[] Data, bool Serialized)> files)
    {
        int width = 0, height = 0, format = 0, streamOffset = 0, streamSize = 0;
        byte[] data = [];
        var stream = "";
        for (var i = 1; i < nodes.Count; i = End(nodes, i))
        {
            switch (nodes[i].Name)
            {
                case "m_Width":
                    width = reader.Int32();
                    break;
                case "m_Height":
                    height = reader.Int32();
                    break;
                case "m_TextureFormat":
                    format = reader.Int32();
                    break;
                case "image data":
                    data = reader.Bytes(reader.Int32()).ToArray();
                    reader.Align(4);
                    break;
                case "m_StreamData":
                    streamOffset = checked((int)(nodes[i + 1].Size == 8 ? reader.Int64() : reader.UInt32()));
                    streamSize = checked((int)reader.UInt32());
                    stream = Encoding.UTF8.GetString(reader.Bytes(reader.Int32()));
                    reader.Align(4);
                    break;
                default:
                    Skip(ref reader, nodes, i);
                    break;
            }
        }
        if (data.Length == 0 && stream.Length > 0)
        {
            data = files[stream[(stream.LastIndexOf('/') + 1)..]].Data.AsSpan(streamOffset, streamSize).ToArray();
        }
        return new UnityTexture(width, height, format, data);
    }

    private static List<Node> ReadNodes(ref Reader reader)
    {
        var count = reader.Int32();
        var textSize = reader.Int32();
        var raw = new List<(int Level, bool Array, uint Name, int Size, bool Aligned)>();
        for (var i = 0; i < count; i++)
        {
            reader.Bytes(2);
            var level = reader.Bytes(1)[0];
            var array = (reader.Bytes(1)[0] & 1) != 0;
            reader.UInt32();
            var name = reader.UInt32();
            var size = reader.Int32();
            reader.Int32();
            var aligned = (reader.UInt32() & 0x4000) != 0;
            reader.Bytes(8);
            raw.Add((level, array, name, size, aligned));
        }
        var text = reader.Bytes(textSize).ToArray();
        return raw.Select(n => new Node(n.Level, n.Array, NodeName(text, n.Name), n.Size, n.Aligned)).ToList();
    }

    private static string NodeName(byte[] text, uint offset)
    {
        return offset < text.Length ? new Reader(text, false) { Position = (int)offset }.Text() : "";
    }

    private static int End(List<Node> nodes, int index)
    {
        var end = index + 1;
        while (end < nodes.Count && nodes[end].Level > nodes[index].Level)
        {
            end++;
        }
        return end;
    }

    private static void Skip(ref Reader reader, List<Node> nodes, int index)
    {
        var node = nodes[index];
        var end = End(nodes, index);
        if (node.Array)
        {
            var count = reader.Int32();
            var element = index + 2;
            if (End(nodes, element) == element + 1)
            {
                reader.Bytes(checked(count * nodes[element].Size));
            }
            else
            {
                for (; count > 0; count--)
                {
                    Skip(ref reader, nodes, element);
                }
            }
        }
        else if (end == index + 1)
        {
            reader.Bytes(node.Size);
        }
        else
        {
            for (var child = index + 1; child < end; child = End(nodes, child))
            {
                Skip(ref reader, nodes, child);
            }
        }
        if (node.Aligned)
        {
            reader.Align(4);
        }
    }

    private sealed record Node(int Level, bool Array, string Name, int Size, bool Aligned);

    private ref struct Reader(ReadOnlySpan<byte> data, bool bigEndian)
    {
        private readonly ReadOnlySpan<byte> _data = data;

        public int Position { get; set; }

        public ReadOnlySpan<byte> Bytes(int count)
        {
            var bytes = _data.Slice(Position, count);
            Position += count;
            return bytes;
        }

        public ushort UInt16() => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(Bytes(2)) : BinaryPrimitives.ReadUInt16LittleEndian(Bytes(2));

        public uint UInt32() => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(Bytes(4)) : BinaryPrimitives.ReadUInt32LittleEndian(Bytes(4));

        public int Int32() => unchecked((int)UInt32());

        public long Int64() => bigEndian ? BinaryPrimitives.ReadInt64BigEndian(Bytes(8)) : BinaryPrimitives.ReadInt64LittleEndian(Bytes(8));

        public string Text()
        {
            var length = _data[Position..].IndexOf((byte)0);
            var text = Encoding.UTF8.GetString(Bytes(length));
            Position++;
            return text;
        }

        public void Align(int size) => Position = (Position + size - 1) / size * size;
    }
}
