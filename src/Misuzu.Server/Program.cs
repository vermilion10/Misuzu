using System.Net;
using Campus.Common.Proto.Client.Api;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Misuzu.Protocol;
using Misuzu.Server;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
builder.Configuration.AddCommandLine(args);
var options = builder.Configuration.GetSection("Server").Get<ServerOptions>() ?? new ServerOptions();

builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(IPAddress.Loopback, options.GrpcPort, l => l.Protocols = HttpProtocols.Http2);
    k.Listen(IPAddress.Loopback, options.AuthPort, l => l.Protocols = HttpProtocols.Http1);
    k.Limits.MaxRequestBodySize = null;
});
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

var catalog = new ProtocolCatalog();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(catalog);
builder.Services.AddSingleton(new MessageCodec(options.Keyword, options.CompressResponses ? MessageCodec.DefaultCompressThreshold : int.MaxValue));
builder.Services.AddSingleton(sp =>
{
    var directory = Path.GetFullPath(options.ReplayDirectory, builder.Environment.ContentRootPath);
    return new ReplayStore(catalog, directory, sp.GetRequiredService<ILoggerFactory>().CreateLogger<ReplayStore>());
});
builder.Services.AddSingleton<GrpcDispatcher>();
builder.Services.AddSingleton<FirebaseEndpoints>();

var app = builder.Build();
var replay = app.Services.GetRequiredService<ReplayStore>();
var dispatcher = app.Services.GetRequiredService<GrpcDispatcher>();
var firebase = app.Services.GetRequiredService<FirebaseEndpoints>();

dispatcher.Map("/client.api.System/Check", _ =>
{
    var response = replay.Find("/client.api.System/Check") is SystemCheckResponse recorded
        ? recorded.Clone()
        : new SystemCheckResponse { OctoHost = "Prd" };
    response.MaintenanceInfo = new SystemCheckResponse.Types.MaintenanceInfo();
    response.ReviewInfo = new SystemCheckResponse.Types.ReviewInfo();
    return response;
});

dispatcher.Map("/client.api.Auth/Create", _ =>
{
    app.Logger.LogInformation("Auth.Create: issuing a local custom token");
    return new AuthCreateResponse { Token = LocalTokens.Opaque("misuzu-custom") };
});

dispatcher.Map("/client.api.Auth/Login", request =>
{
    var login = (AuthLoginRequest)request;
    app.Logger.LogInformation("Auth.Login: id token {Token}", LocalTokens.Describe(login.IdToken));
    return new AuthLoginResponse { GameAuthToken = LocalTokens.Opaque("misuzu-game") };
});

app.Logger.LogInformation("Loaded {Files} proto files, {Methods} RPCs", catalog.Files.Count, catalog.MethodCount);
app.Logger.LogInformation("Replaying {Count} recorded responses from {Directory}", replay.Count, replay.Directory);
app.Logger.LogInformation("gRPC on http://127.0.0.1:{Grpc} (HTTP/2 cleartext), auth on http://127.0.0.1:{Auth}", options.GrpcPort, options.AuthPort);

app.Run(context => context.Connection.LocalPort == options.AuthPort
    ? firebase.HandleAsync(context)
    : dispatcher.HandleAsync(context));

app.Run();
