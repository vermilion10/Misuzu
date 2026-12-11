using System.Text.Json;
using System.Text.RegularExpressions;
using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Cards;
using Misuzu.Server.Daily;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Admin;

public sealed partial class AdminApi(LocalAccount account, MasterStore master, Collection collection, ServerOptions options, ILogger<AdminApi> logger)
{
    public const string Header = "X-Misuzu-Admin";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _backups = Path.Combine(Path.GetDirectoryName(account.DatabasePath)!, "backups");

    public sealed record BalanceRequest(int Free, int Paid);
    public sealed record QuantityRequest(int Quantity);
    public sealed record ItemRequest(string ItemId, long Quantity);
    public sealed record IdolCardRequest(string Id, bool Owned, int LevelLimitRank, int PotentialRank);
    public sealed record SupportCardRequest(string Id, bool Owned, int LevelLimitRank, int Level, int Stock);
    public sealed record SettingsRequest(bool OwnEverything);
    public sealed record GiftRequest(string ResourceType, string ResourceId, int Quantity, string Message);
    public sealed record NameRequest(string Name);
    public sealed record LabelRequest(string? Label);
    public sealed record ResetRequest(string What);

    public async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        try
        {
            if (HttpMethods.IsGet(context.Request.Method) && (path == "/admin" || path == "/admin/"))
            {
                await Page(context);
                return;
            }
            if (!path.StartsWith("/admin/api/", StringComparison.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            var route = context.Request.Method + " " + path["/admin/api/".Length..];
            if (!HttpMethods.IsGet(context.Request.Method) && context.Request.Headers[Header] != "1")
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            object? result = route switch
            {
                "GET summary" => await Read(Summary),
                "POST balance" => await Write(context, (BalanceRequest r, UserTransaction tx) => SetBalance(tx, r)),
                "POST ap" => await Write(context, (QuantityRequest r, UserTransaction tx) => SetActionPoints(tx, r.Quantity)),
                "GET items" => await Read(Items),
                "POST items" => await Write(context, (ItemRequest r, UserTransaction tx) => SetItem(tx, r.ItemId, r.Quantity)),
                "GET cards" => await Read(Cards),
                "POST cards/idol" => await Write(context, (IdolCardRequest r, UserTransaction tx) => SetIdolCard(tx, r)),
                "POST cards/support" => await Write(context, (SupportCardRequest r, UserTransaction tx) => SetSupportCard(tx, r)),
                "POST cards/max-all" => await Run(tx => collection.OwnEverything(tx)),
                "POST settings" => await Write(context, (SettingsRequest r, UserTransaction tx) => AdminSettings.SetOwnEverything(tx, r.OwnEverything)),
                "GET gifts" => await Read(GiftList),
                "POST gifts" => await Write(context, (GiftRequest r, UserTransaction tx) => SendGift(tx, r)),
                "POST gifts/delete" => await Write(context, (NameRequest r, UserTransaction tx) => Gifts.Delete(tx, r.Name)),
                "POST daily/reset" => await Write(context, (ResetRequest r, UserTransaction tx) => ResetDaily(tx, r.What)),
                "GET backups" => Backups(),
                "POST backups" => CreateBackup((await Body<LabelRequest>(context)).Label),
                "POST backups/restore" => RestoreBackup((await Body<NameRequest>(context)).Name),
                "POST backups/delete" => DeleteBackup((await Body<NameRequest>(context)).Name),
                _ => null,
            };
            if (result is null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            await context.Response.WriteAsJsonAsync(result, Json, context.RequestAborted);
        }
        catch (Exception ex) when (ex is GameErrorException or InvalidOperationException or ArgumentException or JsonException or KeyNotFoundException)
        {
            logger.LogWarning("Admin {Path} failed: {Error}", path, ex.Message);
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { error = ex.Message }, Json, context.RequestAborted);
        }
    }

    private static async Task Page(HttpContext context)
    {
        await using var stream = typeof(AdminApi).Assembly.GetManifestResourceStream("Misuzu.Server.Admin.admin.html")
            ?? throw new InvalidOperationException("admin page is missing from the build");
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        await stream.CopyToAsync(context.Response.Body, context.RequestAborted);
    }

    private async Task<object> Read(Func<UserTransaction, object> body)
    {
        using var tx = await account.BeginAsync();
        return body(tx);
    }

    private async Task<object> Run(Action<UserTransaction> body)
    {
        using var tx = await account.BeginAsync();
        body(tx);
        tx.Commit();
        return new { ok = true };
    }

    private async Task<object> Write<T>(HttpContext context, Action<T, UserTransaction> body)
    {
        var request = await Body<T>(context);
        return await Run(tx => body(request, tx));
    }

    private static async Task<T> Body<T>(HttpContext context)
    {
        return await JsonSerializer.DeserializeAsync<T>(context.Request.Body, Json, context.RequestAborted)
            ?? throw new JsonException("empty request body");
    }

    private object Summary(UserTransaction tx)
    {
        var profile = tx.Single<UserProfile>();
        var balance = tx.Single<UserBalance>();
        var points = ActionPoints.Settle(tx, master);
        var setting = master.All<Master.Setting>().First();
        return new
        {
            name = profile.Name,
            level = Produce.ProduceStarter.ProducerLevel(master, profile.Exp),
            freeJewel = balance.FreeBalance,
            paidJewel = balance.PaidBalance,
            money = Quantity(tx, "item-money"),
            actionPoints = points.Quantity,
            actionPointMax = setting.ActionPointMaxValue,
            loginDays = tx.Find<UserCount>(CountType.Login)?.TotalCount ?? 0,
            gifts = Gifts.Count(tx),
            idolCards = tx.All<UserIdolCard>().Count,
            supportCards = tx.All<UserSupportCard>().Count,
            ownEverything = AdminSettings.OwnEverything(tx),
            ownEverythingFlag = options.OwnEverything,
        };
    }

    private void SetBalance(UserTransaction tx, BalanceRequest request)
    {
        if (request.Free < 0 || request.Paid < 0)
        {
            throw new ArgumentException("jewels cannot be negative");
        }
        var balance = tx.Single<UserBalance>();
        balance.FreeBalance = request.Free;
        balance.PaidBalance = request.Paid;
        tx.Put(balance);
    }

    private void SetActionPoints(UserTransaction tx, int quantity)
    {
        if (quantity < 0)
        {
            throw new ArgumentException("action points cannot be negative");
        }
        var points = ActionPoints.Settle(tx, master);
        points.Quantity = quantity;
        points.QuantityUpdateTime = tx.Now.ToUnixTimeMilliseconds();
        tx.Put(points);
    }

    private object Items(UserTransaction tx)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        var owned = tx.All<UserItem>()
            .Where(i => i.ExpiryTime == 0 || i.ExpiryTime > now)
            .GroupBy(i => i.ItemId)
            .ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));
        return master.All<Master.Item>()
            .OrderBy(i => i.Type).ThenBy(i => i.Order).ThenBy(i => i.Id, StringComparer.Ordinal)
            .Select(i => new { id = i.Id, name = i.Name, type = i.Type.ToString(), description = i.Description, quantity = owned.GetValueOrDefault(i.Id) })
            .ToList();
    }

    private void SetItem(UserTransaction tx, string itemId, long quantity)
    {
        _ = master.Find<Master.Item>(itemId) ?? throw new KeyNotFoundException($"item {itemId}");
        if (quantity < 0)
        {
            throw new ArgumentException("quantity cannot be negative");
        }
        var now = tx.Now.ToUnixTimeMilliseconds();
        var expiring = tx.All<UserItem>().Where(i => i.ItemId == itemId && i.ExpiryTime > now).Sum(i => i.Quantity);
        var stack = tx.All<UserItem>().FirstOrDefault(i => i.ItemId == itemId && i.ExpiryTime == 0) ?? new UserItem { ItemId = itemId };
        stack.Quantity = Math.Max(0, quantity - expiring);
        tx.Put(stack);
    }

    private object Cards(UserTransaction tx)
    {
        var characters = master.All<Master.Character>().ToDictionary(c => c.Id, c => c.LastName + c.FirstName);
        var potentials = master.All<Master.IdolCardPotential>().GroupBy(p => p.Id).ToDictionary(g => g.Key, g => (int)g.Max(p => p.Rank));
        var limits = master.All<Master.SupportCardLevelLimit>().ToLookup(l => l.Id);
        return new
        {
            idol = master.All<Master.IdolCard>().OrderBy(c => c.CharacterId, StringComparer.Ordinal).ThenBy(c => c.Id, StringComparer.Ordinal).Select(c =>
            {
                var owned = tx.Find<UserIdolCard>(c.Id);
                return new
                {
                    id = c.Id,
                    name = c.Name,
                    character = characters.GetValueOrDefault(c.CharacterId, c.CharacterId),
                    rarity = Rarity(c.Rarity.ToString()),
                    owned = owned is not null,
                    levelLimitRank = (int)(owned?.LevelLimitRank ?? 0),
                    maxLevelLimitRank = (int)c.MaxIdolCardLevelLimitRank,
                    potentialRank = (int)(owned?.PotentialRank ?? 0),
                    maxPotentialRank = potentials.GetValueOrDefault(c.IdolCardPotentialId),
                };
            }).ToList(),
            support = master.All<Master.SupportCard>().OrderBy(c => c.Id, StringComparer.Ordinal).Select(c =>
            {
                var owned = tx.Find<UserSupportCard>(c.Id);
                var caps = limits[c.SupportCardLevelLimitId].ToDictionary(l => (int)l.Rank, l => l.LevelLimit);
                return new
                {
                    id = c.Id,
                    name = c.Name,
                    rarity = Rarity(c.Rarity.ToString()),
                    type = c.Type.ToString(),
                    owned = owned is not null,
                    level = owned?.Level ?? 0,
                    levelLimitRank = (int)(owned?.LevelLimitRank ?? 0),
                    stock = owned?.StockQuantity ?? 0,
                    levelCaps = caps,
                };
            }).ToList(),
        };
    }

    private void SetIdolCard(UserTransaction tx, IdolCardRequest request)
    {
        var definition = master.Find<Master.IdolCard>(request.Id) ?? throw new KeyNotFoundException($"idol card {request.Id}");
        var card = tx.Find<UserIdolCard>(request.Id);
        if (!request.Owned)
        {
            if (card is not null)
            {
                tx.Delete(card);
            }
            return;
        }
        if (card is null)
        {
            collection.GrantIdolCard(tx, definition.Id, definition.OriginalIdolCardSkinId);
            card = tx.Find<UserIdolCard>(request.Id)!;
        }
        var maxPotential = master.All<Master.IdolCardPotential>().Where(p => p.Id == definition.IdolCardPotentialId).Select(p => (int)p.Rank).DefaultIfEmpty(0).Max();
        card.LevelLimitRank = (IdolCardLevelLimitRank)Math.Clamp(request.LevelLimitRank, 0, (int)definition.MaxIdolCardLevelLimitRank);
        card.PotentialRank = (IdolCardPotentialRank)Math.Clamp(request.PotentialRank, 0, maxPotential);
        tx.Put(card);
    }

    private void SetSupportCard(UserTransaction tx, SupportCardRequest request)
    {
        var definition = master.Find<Master.SupportCard>(request.Id) ?? throw new KeyNotFoundException($"support card {request.Id}");
        var card = tx.Find<UserSupportCard>(request.Id);
        if (!request.Owned)
        {
            if (card is not null)
            {
                tx.Delete(card);
            }
            return;
        }
        var caps = master.All<Master.SupportCardLevelLimit>().Where(l => l.Id == definition.SupportCardLevelLimitId).ToDictionary(l => (int)l.Rank, l => l.LevelLimit);
        var rank = Math.Clamp(request.LevelLimitRank, 0, caps.Count == 0 ? 0 : caps.Keys.Max());
        card ??= new UserSupportCard { SupportCardId = request.Id, CreatedTime = tx.Now.ToUnixTimeMilliseconds() };
        card.LevelLimitRank = (SupportCardLevelLimitRank)rank;
        card.Level = Math.Clamp(request.Level, 1, caps.GetValueOrDefault(rank, 1));
        card.StockQuantity = Math.Max(0, request.Stock);
        tx.Put(card);
    }

    private object GiftList(UserTransaction tx)
    {
        return new
        {
            pending = Gifts.Open(tx).Select(g => new { id = g.UserGiftId, resourceType = g.ResourceType.ToString(), resourceId = g.ResourceId, quantity = g.Quantity, message = g.Message, createdAt = g.CreatedAt, limitTime = g.LimitTime }),
            history = Gifts.Received(tx, 100).Select(h => new { id = h.UserGiftId, resourceType = h.ResourceType.ToString(), resourceId = h.ResourceId, quantity = h.Quantity, message = h.Message, sentTime = h.SentTime, receivedTime = h.ReceivedTime }),
        };
    }

    private void SendGift(UserTransaction tx, GiftRequest request)
    {
        if (request.Quantity <= 0)
        {
            throw new ArgumentException("quantity must be positive");
        }
        var message = string.IsNullOrWhiteSpace(request.Message) ? "運営からのプレゼントです" : request.Message.Trim();
        switch (request.ResourceType)
        {
            case "Item":
                _ = master.Find<Master.Item>(request.ResourceId) ?? throw new KeyNotFoundException($"item {request.ResourceId}");
                Gifts.Send(tx, ResourceType.Item, request.ResourceId, request.Quantity, message);
                break;
            case "JewelTotal":
                Gifts.Send(tx, ResourceType.JewelTotal, "", request.Quantity, message);
                break;
            default:
                throw new ArgumentException($"gifts of {request.ResourceType} are not supported");
        }
    }

    private void ResetDaily(UserTransaction tx, string what)
    {
        var all = what == "all";
        if (all || what == "loginBonus")
        {
            LoginBonus.ResetToday(tx);
        }
        if (all || what == "freeRetry")
        {
            if (tx.Find<UserCount>(CountType.ProduceContinue) is { } retries)
            {
                retries.DailyCount = 0;
                tx.Put(retries);
            }
        }
        if (all || what == "gacha")
        {
            foreach (var button in tx.All<UserGashaButton>().Where(b => b.TodayDrawCount > 0).ToList())
            {
                button.TodayDrawCount = 0;
                tx.Put(button);
            }
        }
        if (!all && what is not ("loginBonus" or "freeRetry" or "gacha"))
        {
            throw new ArgumentException($"unknown reset {what}");
        }
    }

    private object Backups()
    {
        Directory.CreateDirectory(_backups);
        return new DirectoryInfo(_backups).GetFiles("*.db")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => new { name = f.Name, size = f.Length, created = new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds() })
            .ToList();
    }

    private object CreateBackup(string? label)
    {
        Directory.CreateDirectory(_backups);
        var suffix = string.IsNullOrWhiteSpace(label) ? "" : "-" + Unsafe().Replace(label.Trim(), "-");
        var name = DateTime.Now.ToString("yyyyMMdd-HHmmss") + suffix + ".db";
        account.Export(Path.Combine(_backups, name));
        logger.LogInformation("Admin backup {Name} created", name);
        return new { name };
    }

    private object RestoreBackup(string name)
    {
        var path = BackupPath(name);
        var safety = CreateBackup("before-restore");
        var rows = account.Import(path);
        logger.LogInformation("Admin restored {Name} ({Rows} rows)", name, rows);
        return new { rows, safety };
    }

    private object DeleteBackup(string name)
    {
        File.Delete(BackupPath(name));
        return new { ok = true };
    }

    private string BackupPath(string name)
    {
        if (name != Path.GetFileName(name) || !name.EndsWith(".db", StringComparison.Ordinal))
        {
            throw new ArgumentException($"bad backup name {name}");
        }
        var path = Path.Combine(_backups, name);
        return File.Exists(path) ? path : throw new KeyNotFoundException($"backup {name}");
    }

    private static long Quantity(UserTransaction tx, string itemId)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        return tx.All<UserItem>().Where(i => i.ItemId == itemId && (i.ExpiryTime == 0 || i.ExpiryTime > now)).Sum(i => i.Quantity);
    }

    private static string Rarity(string value) => value.ToUpperInvariant();

    [GeneratedRegex("[^A-Za-z0-9_-]+")]
    private static partial Regex Unsafe();
}
