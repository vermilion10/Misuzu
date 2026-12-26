using System.Net;
using Campus.Common.Proto.Client.Api;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Misuzu.Protocol;
using Misuzu.Server;
using Misuzu.Server.Handlers;
using Misuzu.Server.State;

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
builder.Services.AddSingleton(sp => new MasterStore(
    sp.GetRequiredService<ReplayStore>().Find("/client.api.Master/Get") as MasterGetResponse,
    options.ClientDataPath,
    Path.GetFullPath(options.MasterDirectory, builder.Environment.ContentRootPath),
    sp.GetRequiredService<ILoggerFactory>().CreateLogger<MasterStore>()));
builder.Services.AddSingleton(_ => new AccountStore(Path.GetFullPath(options.DatabasePath, builder.Environment.ContentRootPath)));
builder.Services.AddSingleton(sp =>
{
    var store = sp.GetRequiredService<AccountStore>();
    var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger<LocalAccount>();
    if (store.FindAccount(options.LocalUserId) is { } existing)
    {
        logger.LogInformation("Account {User}: {Rows} rows in {Path}", options.LocalUserId, store.CountRows(existing), store.Path);
        return new LocalAccount(store, existing);
    }
    var seed = sp.GetRequiredService<ReplayStore>().Find("/client.api.User/Get") is UserGetResponse recorded
        ? recorded.UserData
        : null;
    if (seed is null)
    {
        logger.LogWarning("No recorded User.Get to seed from; account {User} starts empty", options.LocalUserId);
    }
    var created = store.CreateAccount(options.LocalUserId, seed ?? new Campus.Common.Proto.Client.Api.Common.UserData());
    logger.LogInformation("Account {User} created with {Rows} rows in {Path}", options.LocalUserId, store.CountRows(created), store.Path);
    return new LocalAccount(store, created);
});
builder.Services.AddSingleton<SessionKick>();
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

AccountHandlers.Register(dispatcher);
var master = app.Services.GetRequiredService<MasterStore>();
var collection = new Misuzu.Server.Cards.Collection(master);
var gacha = new Misuzu.Server.Cards.Gacha(master, replay, collection, Random.Shared);
var scoreRush = new Misuzu.Server.Daily.ScoreRush(replay, master);
var coinGacha = new Misuzu.Server.Cards.CoinGacha(master, replay, collection, scoreRush, Random.Shared);
var refineSeasons = new Misuzu.Server.Refine.RefineSeasons(master, replay);
var contestTeams = new Misuzu.Server.Contests.ContestTeams(master, refineSeasons.AppVersion, refineSeasons.MasterVersion);
var contestRivals = new Misuzu.Server.Contests.ContestRivals(replay, contestTeams);
var players = new Misuzu.Server.Social.PlayerDirectory(replay, master, contestRivals);
var friends = new Misuzu.Server.Social.Friends(master, replay, players);
var guilds = new Misuzu.Server.Social.Guilds(master, players, friends, new Misuzu.Server.Social.GuildCatalog(master, replay, players), tx => ProfileHandlers.Self(tx, replay, master));
ProfileHandlers.Register(dispatcher, replay, master, friends, guilds);
GuildHandlers.Register(dispatcher, guilds);
var notices = new Misuzu.Server.Social.NoticeBoard(replay, master, gacha, $"http://127.0.0.1:{options.AuthPort}");
SocialHandlers.Register(dispatcher, notices, friends);
var producerRankings = new Misuzu.Server.Social.ProducerRankings(master, replay, players);
ProducerRankingHandlers.Register(dispatcher, producerRankings);
RefineHandlers.Register(dispatcher, master, replay, refineSeasons, friends, options.ProduceRandomSeed is { } refineSeed ? new Random(refineSeed) : Random.Shared);
var contest = new Misuzu.Server.Contests.Contest(master, replay, new Misuzu.Server.Contests.ContestSeasons(master), contestTeams, contestRivals, Random.Shared);
DailyHandlers.Register(dispatcher, master, replay, gacha, scoreRush, collection, refineSeasons, contest, guilds, options.OwnEverything);
ContestHandlers.Register(dispatcher, contest, friends);
var missions = new Misuzu.Server.Daily.Missions(master, friends, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Misuzu.Server.Missions"));
var trails = new Misuzu.Server.Daily.Trails(master, replay, missions);
missions.Counting += trails.Count;
ScoreRushHandlers.Register(dispatcher, scoreRush, coinGacha, trails);
Misuzu.Server.Produce.ExamReplays.AppVersion = refineSeasons.AppVersion;
Misuzu.Server.Produce.ExamReplays.MasterVersion = refineSeasons.MasterVersion;
var photos = new Misuzu.Server.State.PhotoStorage(Path.Combine(Path.GetDirectoryName(app.Services.GetRequiredService<LocalAccount>().DatabasePath)!, "storage"), app.Services.GetRequiredService<ILoggerFactory>().CreateLogger<Misuzu.Server.State.PhotoStorage>());
var idolRoad = new Misuzu.Server.Road.IdolRoad(master, replay, missions, producerRankings, Random.Shared);
var shop = new Misuzu.Server.Daily.Shop(master, replay, collection, missions);
var images = new Misuzu.Server.Images.GameImages(options.ClientInstallPath, options.DownloadImages, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger<Misuzu.Server.Images.GameImages>());
var admin = new Misuzu.Server.Admin.AdminApi(app.Services.GetRequiredService<LocalAccount>(), master, collection, missions, idolRoad, contest, shop, images, app.Services.GetRequiredService<SessionKick>(), options, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger<Misuzu.Server.Admin.AdminApi>());
CardHandlers.Register(dispatcher, master);
GashaHandlers.Register(dispatcher, gacha, coinGacha);
MissionHandlers.Register(dispatcher, missions);
TowerHandlers.Register(dispatcher, idolRoad, friends);
ShopHandlers.Register(dispatcher, shop);
PhotoHandlers.Register(dispatcher, master, photos);
BondHandlers.Register(dispatcher, master, missions);
CollectionHandlers.Register(dispatcher, master);
ItemHandlers.Register(dispatcher, master, replay, collection, missions);
PreferenceHandlers.Register(dispatcher, master);
ExchangeHandlers.Register(dispatcher, new Misuzu.Server.Daily.Exchanges(master, replay, collection));
dispatcher.Map<Google.Protobuf.WellKnownTypes.Empty>("/client.api.Seminar/ListExam", (_, _) => new Campus.Common.Proto.Client.Api.SeminarListExamResponse());
if (options.ProduceEnabled)
{
    ProduceHandlers.Register(dispatcher, master, replay, scoreRush, friends, producerRankings, options.ProduceRandomSeed is { } seed ? new Random(seed) : Random.Shared, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Misuzu.Server.Produce"));
}

using (var seed = await app.Services.GetRequiredService<LocalAccount>().BeginAsync())
{
    if (ProfileHandlers.SeedLayouts(seed, replay) is > 0 and var layouts)
    {
        app.Logger.LogInformation("Seeded {Count} business card layouts from the recorded Meishi.List", layouts);
    }
    seed.Commit();
}

app.Logger.LogInformation("Loaded {Files} proto files, {Methods} RPCs", catalog.Files.Count, catalog.MethodCount);
app.Logger.LogInformation("{Handlers} RPCs handled locally", dispatcher.HandlerCount);
app.Logger.LogInformation("Replaying {Count} recorded responses from {Directory}", replay.Count, replay.Directory);
app.Logger.LogInformation("gRPC on http://127.0.0.1:{Grpc} (HTTP/2 cleartext), auth on http://127.0.0.1:{Auth}", options.GrpcPort, options.AuthPort);
app.Logger.LogInformation("Admin page on http://127.0.0.1:{Auth}/admin", options.AuthPort);

app.Run(context => context.Connection.LocalPort != options.AuthPort
    ? dispatcher.HandleAsync(context)
    : context.Request.Path.StartsWithSegments("/notice")
        ? notices.Handle(context)
    : context.Request.Path.StartsWithSegments("/admin")
        ? admin.HandleAsync(context)
        : context.Request.Path.StartsWithSegments("/v0/b")
            ? photos.HandleAsync(context)
        : HttpMethods.IsGet(context.Request.Method) && context.Request.Path == "/"
            ? RedirectToAdmin(context)
            : firebase.HandleAsync(context));

app.Run();

static Task RedirectToAdmin(HttpContext context)
{
    context.Response.Redirect("/admin");
    return Task.CompletedTask;
}
