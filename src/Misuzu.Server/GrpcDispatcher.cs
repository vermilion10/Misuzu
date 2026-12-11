using System.Diagnostics;
using System.Text;
using Campus.Common.Proto.Client.Enums;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Microsoft.AspNetCore.Http.Features;
using Misuzu.Protocol;
using Misuzu.Server.State;

namespace Misuzu.Server;

public sealed class GrpcDispatcher(ProtocolCatalog catalog, MessageCodec codec, ReplayStore replay, LocalAccount account, SessionKick kick, ILogger<GrpcDispatcher> logger)
{
    private const string CommonResponseField = "commonResponse";

    private readonly Dictionary<string, Func<IMessage, CancellationToken, Task<IMessage>>> _handlers = new(StringComparer.Ordinal);

    public int HandlerCount => _handlers.Count;

    public void Map(string path, Func<IMessage, IMessage> handler)
    {
        Register(path, typeof(IMessage), (request, _) => Task.FromResult(handler(request)));
    }

    public Action<UserTransaction>? BeforeCommit { get; set; }

    public void Map<TRequest>(string path, Func<TRequest, UserTransaction, IMessage?> handler) where TRequest : IMessage
    {
        var outputType = catalog.FindMethod(path)?.OutputType;
        Register(path, typeof(TRequest), async (request, cancellationToken) =>
        {
            using var transaction = await account.BeginAsync(cancellationToken);
            var response = handler((TRequest)request, transaction) ?? CreateEmpty(outputType!);
            BeforeCommit?.Invoke(transaction);
            var common = transaction.Commit();
            response.Descriptor.FindFieldByName(CommonResponseField)?.Accessor.SetValue(response, common);
            return response;
        });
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

        if (logger.IsEnabled(LogLevel.Debug) && !path.StartsWith("/client.api.Auth/", StringComparison.Ordinal) && path != "/client.api.System/Check")
        {
            var json = catalog.Formatter.Format(request);
            logger.LogDebug("{Path} request {Json}", path, json.Length > 4000 ? json[..4000] + "..." : json);
        }

        if (kick.ShouldKick(path))
        {
            logger.LogInformation("{Path} sent the game back to the title screen after an admin change", path);
            FinishWithError(context, new GameErrorException(ErrorCode.DataUpdated, "account changed on the admin page", "title", SessionKick.Message));
            return;
        }

        IMessage response;
        string source;
        if (_handlers.TryGetValue(path, out var handler))
        {
            try
            {
                response = await handler(request, context.RequestAborted);
            }
            catch (GameErrorException ex)
            {
                logger.LogWarning("{Path} rejected with {Code}: {Detail}", path, ex.Code, ex.Message);
                FinishWithError(context, ex);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "{Path} handler failed", path);
                FinishWithError(context, new GameErrorException(ErrorCode.Internal, ex.Message));
                return;
            }
            source = "handler";
        }
        else if (replay.Find(path, request) is { } recorded)
        {
            response = recorded;
            source = "replay";
        }
        else
        {
            response = CreateEmpty(method.OutputType);
            source = "empty";
        }

        var encoded = codec.Encode(response.ToByteArray());
        await context.Response.Body.WriteAsync(GrpcFrames.Write(encoded), context.RequestAborted);
        Finish(context, 0, "");

        var level = source == "empty" ? LogLevel.Warning : LogLevel.Information;
        logger.Log(level, "{Path} {Source} req={Req}B res={Res}B {Ms}ms", path, source, buffer.Length, encoded.Length, timer.ElapsedMilliseconds);
    }

    private void Register(string path, Type requestType, Func<IMessage, CancellationToken, Task<IMessage>> handler)
    {
        var method = catalog.FindMethod(path) ?? throw new ArgumentException($"Unknown RPC {path}", nameof(path));
        if (!requestType.IsAssignableFrom(method.InputType.ClrType))
        {
            throw new ArgumentException($"{path} takes {method.InputType.ClrType.Name}, not {requestType.Name}", nameof(path));
        }
        _handlers[path] = handler;
    }

    private static IMessage CreateEmpty(MessageDescriptor descriptor)
    {
        return (IMessage)Activator.CreateInstance(descriptor.ClrType)!;
    }

    private static void FinishWithError(HttpContext context, GameErrorException error)
    {
        context.Response.Headers["x-error-code"] = ((int)error.Code).ToString();
        context.Response.Headers["x-error-action"] = error.Action;
        context.Response.Headers["x-error-message-bin"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(error.DisplayMessage));
        Finish(context, error.GrpcStatus, error.Message);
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
