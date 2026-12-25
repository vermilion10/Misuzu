namespace Misuzu.Server.Images;

public static class Bc7
{
    private static readonly Mode[] Modes =
    [
        new(3, 4, 0, 0, 4, 0, 1, 0, 3, 0),
        new(2, 6, 0, 0, 6, 0, 0, 1, 3, 0),
        new(3, 6, 0, 0, 5, 0, 0, 0, 2, 0),
        new(2, 6, 0, 0, 7, 0, 1, 0, 2, 0),
        new(1, 0, 2, 1, 5, 6, 0, 0, 2, 3),
        new(1, 0, 2, 0, 7, 8, 0, 0, 2, 2),
        new(1, 0, 0, 0, 7, 7, 1, 0, 4, 0),
        new(2, 6, 0, 0, 5, 5, 1, 0, 2, 0),
    ];

    private static readonly ushort[] Pairs =
    [
        0xCCCC, 0x8888, 0xEEEE, 0xECC8, 0xC880, 0xFEEC, 0xFEC8, 0xEC80, 0xC800, 0xFFEC, 0xFE80, 0xE800, 0xFFE8, 0xFF00, 0xFFF0, 0xF000,
        0xF710, 0x008E, 0x7100, 0x08CE, 0x008C, 0x7310, 0x3100, 0x8CCE, 0x088C, 0x3110, 0x6666, 0x366C, 0x17E8, 0x0FF0, 0x718E, 0x399C,
        0xAAAA, 0xF0F0, 0x5A5A, 0x33CC, 0x3C3C, 0x55AA, 0x9696, 0xA55A, 0x73CE, 0x13C8, 0x324C, 0x3BDC, 0x6996, 0xC33C, 0x9966, 0x0660,
        0x0272, 0x04E4, 0x4E40, 0x2720, 0xC936, 0x936C, 0x39C6, 0x639C, 0x9336, 0x9CC6, 0x817E, 0xE718, 0xCCF0, 0x0FCC, 0x7744, 0xEE22,
    ];

    private static readonly uint[] Triples =
    [
        0xAA685050, 0x6A5A5040, 0x5A5A4200, 0x5450A0A8, 0xA5A50000, 0xA0A05050, 0x5555A0A0, 0x5A5A5050,
        0xAA550000, 0xAA555500, 0xAAAA5500, 0x90909090, 0x94949494, 0xA4A4A4A4, 0xA9A59450, 0x2A0A4250,
        0xA5945040, 0x0A425054, 0xA5A5A500, 0x55A0A0A0, 0xA8A85454, 0x6A6A4040, 0xA4A45000, 0x1A1A0500,
        0x0050A4A4, 0xAAA59090, 0x14696914, 0x69691400, 0xA08585A0, 0xAA821414, 0x50A4A450, 0x6A5A0200,
        0xA9A58000, 0x5090A0A8, 0xA8A09050, 0x24242424, 0x00AA5500, 0x24924924, 0x24499224, 0x50A50A50,
        0x500AA550, 0xAAAA4444, 0x66660000, 0xA5A0A5A0, 0x50A050A0, 0x69286928, 0x44AAAA44, 0x66666600,
        0xAA444444, 0x54A854A8, 0x95809580, 0x96969600, 0xA85454A8, 0x80959580, 0xAA141414, 0x96960000,
        0xAAAA1414, 0xA05050A0, 0xA0A5A5A0, 0x96000000, 0x40804080, 0xA9A8A9A8, 0xAAAAAA44, 0x2A4A5254,
    ];

    private static readonly byte[] PairAnchors =
    [
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 2, 8, 2, 2, 8, 8, 15, 2, 8, 2, 2, 8, 8, 2, 2,
        15, 15, 6, 8, 2, 8, 15, 15, 2, 8, 2, 2, 2, 15, 15, 6, 6, 2, 6, 8, 15, 15, 2, 2, 15, 15, 15, 15, 15, 2, 2, 15,
    ];

    private static readonly byte[] SecondAnchors =
    [
        3, 3, 15, 15, 8, 3, 15, 15, 8, 8, 6, 6, 6, 5, 3, 3, 3, 3, 8, 15, 3, 3, 6, 10, 5, 8, 8, 6, 8, 5, 15, 15,
        8, 15, 3, 5, 6, 10, 8, 15, 15, 3, 15, 5, 15, 15, 15, 15, 3, 15, 5, 5, 5, 8, 5, 10, 5, 10, 8, 13, 15, 12, 3, 3,
    ];

    private static readonly byte[] ThirdAnchors =
    [
        15, 8, 8, 3, 15, 15, 3, 8, 15, 15, 15, 15, 15, 15, 15, 8, 15, 8, 15, 3, 15, 8, 15, 8, 3, 15, 6, 10, 15, 15, 10, 8,
        15, 3, 15, 10, 10, 8, 9, 10, 6, 15, 8, 15, 3, 6, 6, 8, 15, 3, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 3, 15, 15, 8,
    ];

    private static readonly byte[][] Weights =
    [
        [],
        [],
        [0, 21, 43, 64],
        [0, 9, 18, 27, 37, 46, 55, 64],
        [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64],
    ];

    public static byte[] Decode(ReadOnlySpan<byte> data, int width, int height)
    {
        var output = new byte[checked(width * height * 4)];
        var columns = (width + 3) / 4;
        Span<byte> block = stackalloc byte[64];
        for (var row = 0; row < (height + 3) / 4; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                DecodeBlock(data.Slice((row * columns + column) * 16, 16), block);
                for (var y = 0; y < 4 && row * 4 + y < height; y++)
                {
                    var visible = Math.Min(4, width - column * 4) * 4;
                    block.Slice(y * 16, visible).CopyTo(output.AsSpan(((row * 4 + y) * width + column * 4) * 4));
                }
            }
        }
        return output;
    }

    private static void DecodeBlock(ReadOnlySpan<byte> data, Span<byte> pixels)
    {
        var bits = new Bits(data);
        var number = 0;
        while (number < 8 && bits.Read(1) == 0)
        {
            number++;
        }
        if (number == 8)
        {
            pixels.Clear();
            return;
        }
        var mode = Modes[number];
        var partition = bits.Read(mode.PartitionBits);
        var rotation = bits.Read(mode.RotationBits);
        var selection = bits.Read(mode.SelectionBits);

        Span<int> ends = stackalloc int[24];
        for (var channel = 0; channel < 4; channel++)
        {
            for (var end = 0; end < mode.Subsets * 2; end++)
            {
                ends[end * 4 + channel] = bits.Read(channel < 3 ? mode.ColorBits : mode.AlphaBits);
            }
        }
        var colorBits = mode.ColorBits;
        var alphaBits = mode.AlphaBits;
        if (mode.EndBits + mode.SharedBits > 0)
        {
            Span<int> extra = stackalloc int[6];
            for (var end = 0; end < mode.Subsets * 2; end++)
            {
                extra[end] = mode.EndBits > 0 || end % 2 == 0 ? bits.Read(1) : extra[end - 1];
            }
            for (var i = 0; i < mode.Subsets * 8; i++)
            {
                ends[i] = ends[i] << 1 | extra[i / 4];
            }
            colorBits++;
            alphaBits += alphaBits > 0 ? 1 : 0;
        }
        for (var i = 0; i < mode.Subsets * 8; i++)
        {
            ends[i] = i % 4 < 3 ? Expand(ends[i], colorBits) : alphaBits > 0 ? Expand(ends[i], alphaBits) : 255;
        }

        Span<int> first = stackalloc int[16];
        Span<int> second = stackalloc int[16];
        for (var i = 0; i < 16; i++)
        {
            first[i] = bits.Read(mode.IndexBits - (IsAnchor(mode.Subsets, partition, i) ? 1 : 0));
        }
        if (mode.SecondIndexBits > 0)
        {
            for (var i = 0; i < 16; i++)
            {
                second[i] = bits.Read(mode.SecondIndexBits - (i == 0 ? 1 : 0));
            }
        }
        for (var i = 0; i < 16; i++)
        {
            var from = Subset(mode.Subsets, partition, i) * 8;
            int color = Weights[mode.IndexBits][first[i]];
            var alpha = mode.SecondIndexBits > 0 ? Weights[mode.SecondIndexBits][second[i]] : color;
            if (selection == 1)
            {
                (color, alpha) = (alpha, color);
            }
            for (var channel = 0; channel < 4; channel++)
            {
                var weight = channel < 3 ? color : alpha;
                pixels[i * 4 + channel] = (byte)((ends[from + channel] * (64 - weight) + ends[from + 4 + channel] * weight + 32) >> 6);
            }
            if (rotation > 0)
            {
                (pixels[i * 4 + rotation - 1], pixels[i * 4 + 3]) = (pixels[i * 4 + 3], pixels[i * 4 + rotation - 1]);
            }
        }
    }

    private static int Expand(int value, int bits)
    {
        value <<= 8 - bits;
        return value | value >> bits;
    }

    private static int Subset(int subsets, int partition, int pixel)
    {
        return subsets switch
        {
            2 => Pairs[partition] >> pixel & 1,
            3 => (int)(Triples[partition] >> pixel * 2 & 3),
            _ => 0,
        };
    }

    private static bool IsAnchor(int subsets, int partition, int pixel)
    {
        return pixel == 0
            || subsets == 2 && pixel == PairAnchors[partition]
            || subsets == 3 && (pixel == SecondAnchors[partition] || pixel == ThirdAnchors[partition]);
    }

    private sealed record Mode(int Subsets, int PartitionBits, int RotationBits, int SelectionBits, int ColorBits, int AlphaBits, int EndBits, int SharedBits, int IndexBits, int SecondIndexBits);

    private ref struct Bits(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public int Read(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++, _position++)
            {
                value |= (_data[_position >> 3] >> (_position & 7) & 1) << i;
            }
            return value;
        }
    }
}
