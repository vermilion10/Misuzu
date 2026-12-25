using System.Buffers.Binary;
using System.IO.Compression;

namespace Misuzu.Server.Images;

public static class Png
{
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
    {
        var value = (uint)n;
        for (var i = 0; i < 8; i++)
        {
            value = (value & 1) != 0 ? 0xEDB88320 ^ value >> 1 : value >> 1;
        }
        return value;
    }).ToArray();

    public static byte[] EncodeBottomUp(byte[] rgba, int width, int height)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        Chunk(output, "IHDR"u8, header);

        using var body = new MemoryStream();
        using (var zlib = new ZLibStream(body, CompressionLevel.Fastest, true))
        {
            var stride = width * 4;
            var line = new byte[stride + 1];
            line[0] = 1;
            for (var y = height - 1; y >= 0; y--)
            {
                var row = rgba.AsSpan(y * stride, stride);
                for (var x = 0; x < stride; x++)
                {
                    line[x + 1] = (byte)(row[x] - (x >= 4 ? row[x - 4] : 0));
                }
                zlib.Write(line);
            }
        }
        Chunk(output, "IDAT"u8, body.ToArray());
        Chunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void Chunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        output.Write(type);
        output.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Update(Update(uint.MaxValue, type), data));
        output.Write(number);
    }

    private static uint Update(uint value, ReadOnlySpan<byte> data)
    {
        foreach (var item in data)
        {
            value = Table[(value ^ item) & 0xff] ^ value >> 8;
        }
        return value;
    }
}
