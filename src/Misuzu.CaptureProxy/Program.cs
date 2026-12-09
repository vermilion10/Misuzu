using System.Diagnostics;
using System.Net;
using Misuzu.CaptureProxy;
using Misuzu.Protocol;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
builder.Configuration.AddCommandLine(args);
var options = builder.Configuration.GetSection("Proxy").Get<ProxyOptions>() ?? new ProxyOptions();
if (!Uri.TryCreate(options.Upstream, UriKind.Absolute, out _))
{
    Console.Error.WriteLine("Proxy:Upstream must be set to the official API URL in appsettings.Local.json or on the command line.");
    return 1;
}

builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(IPAddress.Loopback, options.ListenPort, l => l.Protocols = HttpProtocols.Http2);
    k.Limits.MaxRequestBodySize = null;
});
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

var catalog = new ProtocolCatalog();
var recorder = new CallRecorder(catalog, new MessageCodec(options.Keyword), options.CaptureDirectory);
var upstream = new HttpClient(new SocketsHttpHandler
{
    AutomaticDecompression = DecompressionMethods.None,
    EnableMultipleHttp2Connections = true,
    PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
})
{
    BaseAddress = new Uri(options.Upstream),
    DefaultRequestVersion = HttpVersion.Version20,
    DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
    Timeout = Timeout.InfiniteTimeSpan,
};

string[] skipRequest = ["host", "content-length", "connection", "transfer-encoding", "keep-alive", "upgrade", "proxy-connection"];
string[] skipResponse = ["content-length", "connection", "transfer-encoding", "keep-alive", "upgrade"];

var app = builder.Build();
app.Logger.LogInformation("Loaded {Files} proto files, {Methods} RPCs", catalog.Files.Count, catalog.MethodCount);
app.Logger.LogInformation("Listening on http://127.0.0.1:{Port} (HTTP/2 cleartext), forwarding to {Upstream}", options.ListenPort, options.Upstream);
app.Logger.LogInformation("Captures go to {Directory}", Path.GetFullPath(options.CaptureDirectory));

app.Run(async context =>
{
    var request = context.Request;
    var call = new CallRecord { Path = request.Path.Value ?? "/", StartedAt = DateTimeOffset.Now };
    var timer = Stopwatch.StartNew();

    using var body = new MemoryStream();
    await request.Body.CopyToAsync(body, context.RequestAborted);
    call.RequestBody = body.ToArray();

    var outgoing = new HttpRequestMessage(new HttpMethod(request.Method), request.Path + request.QueryString)
    {
        Version = HttpVersion.Version20,
        VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        Content = new ByteArrayContent(call.RequestBody),
    };

    foreach (var (key, values) in request.Headers)
    {
        foreach (var value in values)
        {
            call.RequestHeaders.Add(new(key, value ?? ""));
        }
        if (key.StartsWith(':') || skipRequest.Contains(key, StringComparer.OrdinalIgnoreCase))
        {
            continue;
        }
        if (!outgoing.Headers.TryAddWithoutValidation(key, (IEnumerable<string>)values))
        {
            outgoing.Content.Headers.TryAddWithoutValidation(key, (IEnumerable<string>)values);
        }
    }

    try
    {
        using var response = await upstream.SendAsync(outgoing, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
        call.ResponseBody = await response.Content.ReadAsByteArrayAsync(context.RequestAborted);
        call.HttpStatus = (int)response.StatusCode;

        context.Response.StatusCode = (int)response.StatusCode;
        foreach (var (key, values) in response.Headers.Concat(response.Content.Headers))
        {
            foreach (var value in values)
            {
                call.ResponseHeaders.Add(new(key, value));
            }
            if (!skipResponse.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                context.Response.Headers[key] = values.ToArray();
            }
        }

        foreach (var (key, values) in response.TrailingHeaders)
        {
            foreach (var value in values)
            {
                call.ResponseTrailers.Add(new(key, value));
            }
        }

        await context.Response.Body.WriteAsync(call.ResponseBody, context.RequestAborted);

        if (context.Response.SupportsTrailers())
        {
            foreach (var (key, values) in response.TrailingHeaders)
            {
                context.Response.AppendTrailer(key, values.ToArray());
            }
        }
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
    {
        call.Error = ex.ToString();
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/grpc";
            context.Response.Headers["grpc-status"] = "14";
            context.Response.Headers["grpc-message"] = Uri.EscapeDataString(ex.Message);
        }
    }

    call.ElapsedMs = timer.ElapsedMilliseconds;
    var grpcStatus = call.ResponseTrailers.Concat(call.ResponseHeaders)
        .FirstOrDefault(h => h.Key.Equals("grpc-status", StringComparison.OrdinalIgnoreCase)).Value ?? "-";
    var file = await recorder.RecordAsync(call);
    app.Logger.LogInformation("{Path} http={Status} grpc={Grpc} req={Req}B res={Res}B {Ms}ms -> {File}",
        call.Path, call.HttpStatus, grpcStatus, call.RequestBody?.Length ?? 0, call.ResponseBody?.Length ?? 0,
        call.ElapsedMs, Path.GetFileName(file));
});

app.Run();
return 0;
