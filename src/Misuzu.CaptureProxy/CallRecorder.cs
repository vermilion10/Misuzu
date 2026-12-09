using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Misuzu.Protocol;
using Google.Protobuf.Reflection;

namespace Misuzu.CaptureProxy;

public sealed class CallRecorder
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly ProtocolCatalog _catalog;
    private readonly MessageCodec _codec;
    private readonly string _directory;
    private int _sequence;

    public CallRecorder(ProtocolCatalog catalog, MessageCodec codec, string directory)
    {
        _catalog = catalog;
        _codec = codec;
        _directory = directory;
        Directory.CreateDirectory(directory);
    }

    public async Task<string> RecordAsync(CallRecord call)
    {
        var method = _catalog.FindMethod(call.Path);
        var root = new JsonObject
        {
            ["path"] = call.Path,
            ["method"] = method?.FullName,
            ["startedAt"] = call.StartedAt.ToString("O"),
            ["elapsedMs"] = call.ElapsedMs,
            ["httpStatus"] = call.HttpStatus,
            ["request"] = new JsonObject
            {
                ["headers"] = Headers(call.RequestHeaders),
                ["messages"] = Messages(call.RequestBody, method?.InputType, call.RequestHeaders),
            },
            ["response"] = new JsonObject
            {
                ["headers"] = Headers(call.ResponseHeaders),
                ["messages"] = Messages(call.ResponseBody, method?.OutputType, call.ResponseHeaders),
                ["trailers"] = Headers(call.ResponseTrailers),
            },
        };

        if (call.Error is not null)
        {
            root["proxyError"] = call.Error;
        }

        var seq = Interlocked.Increment(ref _sequence);
        var name = method is null ? call.Path.Trim('/').Replace('/', '.') : $"{method.Service.Name}.{method.Name}";
        var file = Path.Combine(_directory, $"{call.StartedAt:yyyyMMdd-HHmmss}-{seq:D4}-{Sanitize(name)}.json");
        await File.WriteAllTextAsync(file, root.ToJsonString(Indented));
        return file;
    }

    private JsonArray Messages(byte[]? body, MessageDescriptor? type, IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        var list = new JsonArray();
        if (body is null || body.Length == 0)
        {
            return list;
        }

        List<GrpcFrame> frames;
        try
        {
            frames = GrpcFrames.Parse(body);
        }
        catch (Exception ex)
        {
            list.Add(new JsonObject { ["error"] = ex.Message, ["raw"] = Convert.ToBase64String(body) });
            return list;
        }

        var grpcEncoding = headers.FirstOrDefault(h => h.Key.Equals("grpc-encoding", StringComparison.OrdinalIgnoreCase)).Value;
        foreach (var frame in frames)
        {
            var entry = new JsonObject { ["frameBytes"] = frame.Payload.Length };
            try
            {
                var payload = frame.Compressed ? Gunzip(frame.Payload) : frame.Payload;
                if (frame.Compressed)
                {
                    entry["grpcCompressed"] = grpcEncoding ?? "unknown";
                }

                var decoded = _codec.Decode(payload);
                entry["gzip"] = decoded.Compressed;
                entry["messageKey"] = Convert.ToHexString(decoded.MessageKey);
                entry["protobufBytes"] = decoded.Protobuf.Length;
                if (type is null)
                {
                    entry["protobuf"] = Convert.ToBase64String(decoded.Protobuf);
                }
                else
                {
                    var message = _catalog.Parse(type, decoded.Protobuf);
                    entry["type"] = type.FullName;
                    entry["body"] = JsonNode.Parse(_catalog.Formatter.Format(message));
                }
            }
            catch (Exception ex)
            {
                entry["error"] = ex.Message;
                entry["raw"] = Convert.ToBase64String(frame.Payload);
            }
            list.Add(entry);
        }
        return list;
    }

    private static JsonObject Headers(IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in headers)
        {
            var shown = value;
            if (key.EndsWith("-bin", StringComparison.OrdinalIgnoreCase))
            {
                shown = DecodeBinaryHeader(value);
            }
            obj[key] = obj[key] is null ? shown : obj[key] + ", " + shown;
        }
        return obj;
    }

    private static string DecodeBinaryHeader(string value)
    {
        try
        {
            var padded = value.PadRight(value.Length + (4 - value.Length % 4) % 4, '=');
            var bytes = Convert.FromBase64String(padded);
            var text = Encoding.UTF8.GetString(bytes);
            return text.All(c => !char.IsControl(c) || char.IsWhiteSpace(c)) ? $"{value} (utf8: {text})" : $"{value} (hex: {Convert.ToHexString(bytes)})";
        }
        catch (FormatException)
        {
            return value;
        }
    }

    private static byte[] Gunzip(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}

public sealed class CallRecord
{
    public required string Path { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public long ElapsedMs { get; set; }

    public int HttpStatus { get; set; }

    public List<KeyValuePair<string, string>> RequestHeaders { get; } = [];

    public byte[]? RequestBody { get; set; }

    public List<KeyValuePair<string, string>> ResponseHeaders { get; } = [];

    public byte[]? ResponseBody { get; set; }

    public List<KeyValuePair<string, string>> ResponseTrailers { get; } = [];

    public string? Error { get; set; }
}
