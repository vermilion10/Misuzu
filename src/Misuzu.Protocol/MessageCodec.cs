using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Misuzu.Protocol;

public sealed record DecodedMessage(byte[] Protobuf, bool Compressed, byte[] MessageKey);

public sealed class MessageCodec
{
    public const string ProductionKeyword = "Kb31v85u";
    public const string ReviewKeyword = "H78ZjAch";
    public const int DefaultCompressThreshold = 2048;

    private readonly byte[] _secret;
    private readonly byte[] _aesKey;
    private readonly int _compressThreshold;

    public MessageCodec(string keyword = ProductionKeyword, int compressThreshold = DefaultCompressThreshold)
    {
        _secret = Encoding.UTF8.GetBytes(keyword);
        _aesKey = MD5.HashData(_secret);
        _compressThreshold = compressThreshold;
    }

    public DecodedMessage Decode(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
        {
            return new DecodedMessage([], false, []);
        }

        if (payload.Length < 4)
        {
            throw new InvalidDataException($"Payload too short for header: {payload.Length} bytes");
        }

        var headerSize = BinaryPrimitives.ReadUInt16LittleEndian(payload) + 2;
        var compressed = payload[2] == 1;
        var keyLength = payload[3];
        if (headerSize != keyLength + 4 || payload.Length < headerSize)
        {
            throw new InvalidDataException($"Inconsistent header: size {headerSize}, key length {keyLength}, payload {payload.Length}");
        }

        var messageKey = payload.Slice(4, keyLength).ToArray();
        using var aes = CreateAes(messageKey);
        var plain = aes.DecryptCbc(payload[headerSize..], aes.IV, PaddingMode.PKCS7);
        return new DecodedMessage(compressed ? Gunzip(plain) : plain, compressed, messageKey);
    }

    public byte[] Encode(ReadOnlySpan<byte> protobuf)
    {
        return Encode(protobuf, BitConverter.GetBytes(DateTime.Now.Ticks));
    }

    public byte[] Encode(ReadOnlySpan<byte> protobuf, byte[] messageKey)
    {
        if (protobuf.IsEmpty)
        {
            return [];
        }

        var compress = protobuf.Length > _compressThreshold;
        var body = compress ? Gzip(protobuf) : protobuf.ToArray();
        using var aes = CreateAes(messageKey);
        var cipher = aes.EncryptCbc(body, aes.IV, PaddingMode.PKCS7);

        var headerSize = messageKey.Length + 4;
        var output = new byte[headerSize + cipher.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(output, (ushort)(messageKey.Length + 2));
        output[2] = compress ? (byte)1 : (byte)0;
        output[3] = (byte)messageKey.Length;
        messageKey.CopyTo(output, 4);
        cipher.CopyTo(output, headerSize);
        return output;
    }

    private Aes CreateAes(byte[] messageKey)
    {
        var aes = Aes.Create();
        aes.Key = _aesKey;
        aes.IV = MD5.HashData([.. _secret, .. messageKey]);
        return aes;
    }

    private static byte[] Gzip(ReadOnlySpan<byte> data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(data);
        }
        return output.ToArray();
    }

    private static byte[] Gunzip(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }
}
