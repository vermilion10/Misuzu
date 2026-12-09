using System.Diagnostics;
using Google.Protobuf;
using Microsoft.AspNetCore.Http.Features;
using Misuzu.Protocol;

namespace Misuzu.Server;

public sealed class GrpcDispatcher(ProtocolCatalog catalog, MessageCodec codec, ReplayStore replay, ILogger<GrpcDispatcher> logger)
{
    private readonly Dictionary<string, Func<IMessage, IMessage>> _handlers = new(StringComparer.Ordinal);

    public void Map(string path, Func<IMessage, IMessage> handler)
    {
        if (catalog.FindMethod(path) is null)
        {
            throw new ArgumentException($"Unknown RPC {path}", nameof(path));
        }
        _handlers[path] = handler;
    }

    public async Task HandleAsync(HttpContext context)
    {
        var timer = Stopwatch.StartNew();
        var path = context.Request.Path.Value ?? "/";
        var method = catalog.FindMethod(path);

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/grpc";
        context.Response.Headers["x-server-time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();

        if (method is null)
        {
            logger.LogWarning("{Path} unknown RPC", path);
            Finish(context, 12, "Unknown RPC");
            return;
        }

        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);

        IMessage request;
        try
        {
            var frames = GrpcFrames.Parse(buffer.ToArray());
            var payload = frames.Count == 0 ? [] : frames[0].Payload;
            request = method.InputType.Parser.ParseFrom(codec.Decode(payload).Protobuf);
        }
        catch (Exception ex)
        {
            logger.LogError("{Path} request decode failed: {Error}", path, ex.Message);
            Finish(context, 13, "Request decode failed");
            return;
        }

        IMessage response;
        string source;
        if (_handlers.TryGetValue(path, out var handler))
        {
            response = handler(request);
            source = "handler";
        }
        else if (replay.Find(path) is { } recorded)
        {
            response = recorded;
            source = "replay";
        }
        else
        {
            response = (IMessage)Activator.CreateInstance(method.OutputType.ClrType)!;
            source = "empty";
        }

        var encoded = codec.Encode(response.ToByteArray());
        await context.Response.Body.WriteAsync(GrpcFrames.Write(encoded), context.RequestAborted);
        Finish(context, 0, "");

        var level = source == "empty" ? LogLevel.Warning : LogLevel.Information;
        logger.Log(level, "{Path} {Source} req={Req}B res={Res}B {Ms}ms", path, source, buffer.Length, encoded.Length, timer.ElapsedMilliseconds);
    }

    private static void Finish(HttpContext context, int status, string message)
    {
        if (context.Response.SupportsTrailers())
        {
            context.Response.AppendTrailer("grpc-status", status.ToString());
            context.Response.AppendTrailer("grpc-message", Uri.EscapeDataString(message));
        }
        else
        {
            context.Response.Headers["grpc-status"] = status.ToString();
            context.Response.Headers["grpc-message"] = Uri.EscapeDataString(message);
        }
    }
}
