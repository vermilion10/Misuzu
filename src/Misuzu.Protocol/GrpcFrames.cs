using System.Buffers.Binary;

namespace Misuzu.Protocol;

public sealed record GrpcFrame(bool Compressed, byte[] Payload);

public static class GrpcFrames
{
    public static List<GrpcFrame> Parse(ReadOnlySpan<byte> body)
    {
        var frames = new List<GrpcFrame>();
        while (!body.IsEmpty)
        {
            if (body.Length < 5)
            {
                throw new InvalidDataException($"Truncated gRPC frame header: {body.Length} bytes left");
            }

            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(body[1..]);
            if (body.Length < 5 + length)
            {
                throw new InvalidDataException($"Truncated gRPC frame: need {length}, have {body.Length - 5}");
            }

            frames.Add(new GrpcFrame(body[0] != 0, body.Slice(5, length).ToArray()));
            body = body[(5 + length)..];
        }
        return frames;
    }

    public static byte[] Write(ReadOnlySpan<byte> payload)
    {
        var output = new byte[5 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(1), (uint)payload.Length);
        payload.CopyTo(output.AsSpan(5));
        return output;
    }
}
