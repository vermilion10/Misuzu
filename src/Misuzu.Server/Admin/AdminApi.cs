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

public sealed partial class AdminApi(LocalAccount account, MasterStore master, Collection collection, Missions missions, Misuzu.Server.Road.IdolRoad idolRoad, Misuzu.Server.Contests.Contest contest, Shop shop, Misuzu.Server.Images.GameImages images, SessionKick kick, ServerOptions options, ILogger<AdminApi> logger)
{
    public const string Header = "X-Misuzu-Admin";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly MemoryMaker _memoryMaker = new(master, Random.Shared, images);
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
    public sealed record LevelRequest(int Level);
    public sealed record GradeRequest(int Grade);
    public sealed record BondRequest(string CharacterId, int Level);
    public sealed record AchievementRequest(string Group);
    public sealed record TaskRequest(string Group, int Number);
    public sealed record RoadRequest(string TowerId, int Cleared);
    public sealed record RandomMemoryRequest(string IdolCardId, string? Mode, string? Grade);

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
            if (HttpMethods.IsGet(context.Request.Method) && path.StartsWith("/admin/images/", StringComparison.Ordinal) && path.EndsWith(".png", StringComparison.Ordinal))
            {
                await Image(context, path["/admin/images/".Length..^".png".Length]);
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
                "POST pass" => await Run(shop.GrantPremiumPass),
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
                "GET progress" => await Read(Progress),
                "POST producer" => await Write(context, (LevelRequest r, UserTransaction tx) => Progression.SetLevel(tx, master, r.Level)),
                "POST contest" => await Write(context, (GradeRequest r, UserTransaction tx) => SetContestGrade(tx, r.Grade)),
                "POST bond" => await Write(context, (BondRequest r, UserTransaction tx) => SetBond(tx, r.CharacterId, r.Level)),
                "POST bond/max-all" => await Run(MaxAllBonds),
                "POST tasks/complete" => await Write(context, (TaskRequest r, UserTransaction tx) => CompleteTask(tx, r.Group)),
                "POST tasks/clear" => await Write(context, (TaskRequest r, UserTransaction tx) => ClearTasks(tx, r.Group, r.Number)),
                "POST road" => await Write(context, (RoadRequest r, UserTransaction tx) => SetRoad(tx, r.TowerId, r.Cleared)),
                "POST road/max-all" => await Run(MaxAllRoads),
                "POST achievements/complete" => await Write(context, (AchievementRequest r, UserTransaction tx) => CompleteAchievements(tx, r.Group)),
                "GET memories/options" => await Read(tx => _memoryMaker.Options(tx, context.Request.Query["idolCardId"].ToString(), MemoryMaker.ParseMode(context.Request.Query["mode"].ToString()))),
                "POST memories/random" => await RandomMemory(await Body<RandomMemoryRequest>(context)),
                "POST memories/custom" => await CustomMemory(await Body<MemoryMaker.Custom>(context)),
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
            if (!HttpMethods.IsGet(context.Request.Method) && route is not "POST backups" and not "POST backups/delete")
            {
                kick.Request();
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

    private async Task Image(HttpContext context, string name)
    {
        if (await images.Png(name, context.RequestAborted) is not { } data)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        context.Response.ContentType = "image/png";
        context.Response.ContentLength = data.Length;
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.Body.WriteAsync(data, context.RequestAborted);
    }

    private string? ItemImage(Master.Item item)
    {
        return item.Type == ItemType.IdolCardPiece
            ? CardImage(item.Id.Replace("item-piece-idol_", "cidol-", StringComparison.Ordinal) + "_0")
            : images.Known("img_general_" + item.AssetId) ?? images.Known("img_general_" + item.AssetId.ToLowerInvariant());
    }

    private string? CardImage(string assetId) => images.Known($"img_general_{assetId}_thumb-square") ?? images.Known($"img_general_{assetId}-thumb-square");

    private string? CharacterImage(string characterId) => images.Known($"img_chr_{characterId}_00-thumb-circle");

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

    private void SetContestGrade(UserTransaction tx, int grade)
    {
        contest.SetGrade(tx, grade);
        missions.Apply(tx);
    }

    private void SetRoad(UserTransaction tx, string towerId, int cleared)
    {
        idolRoad.SetCleared(tx, towerId, cleared);
        missions.Apply(tx);
    }

    private void MaxAllRoads(UserTransaction tx)
    {
        foreach (var road in idolRoad.Progress(tx))
        {
            idolRoad.SetCleared(tx, road.TowerId, road.Floors);
        }
        missions.Apply(tx);
    }

    private async Task<object> RandomMemory(RandomMemoryRequest request)
    {
        ResultGrade? grade = null;
        if (!string.IsNullOrEmpty(request.Grade))
        {
            grade = Enum.TryParse<ResultGrade>(request.Grade, true, out var parsed) ? parsed : throw GameErrorException.Invalid($"memory grade {request.Grade}");
        }
        object? result = null;
        var mode = MemoryMaker.ParseMode(request.Mode);
        await Run(tx => result = Describe(_memoryMaker.Random(tx, request.IdolCardId, mode, grade)));
        return result!;
    }

    private async Task<object> CustomMemory(MemoryMaker.Custom request)
    {
        object? result = null;
        await Run(tx => result = Describe(_memoryMaker.Build(tx, request)));
        return result!;
    }

    private object Describe(MemoryMaker.Result result)
    {
        var memory = result.Memory;
        return new
        {
            grade = MemoryMaker.Label(memory.Grade),
            memory.Power,
            mode = result.Mode.ToString(),
            result.Rating,
            result.Scores,
            memory.Vocal,
            memory.Dance,
            memory.Visual,
            memory.Stamina,
            cards = memory.ExamBattleProduceCards.Select(c => (master.All<Master.ProduceCard>().FirstOrDefault(d => d.Id == c.Id && d.UpgradeCount == c.UpgradeCount)?.Name ?? c.Id) + (c.UpgradeCount > 0 ? "+" : "")),
            items = memory.ExamBattleProduceItemIds.Select(id => master.Find<Master.ProduceItem>(id)?.Name ?? id),
        };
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
            level = Progression.Level(master, profile.Exp),
            freeJewel = balance.FreeBalance,
            paidJewel = balance.PaidBalance,
            premiumPass = shop.PremiumPassState(tx),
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

    private object Progress(UserTransaction tx)
    {
        var profile = tx.Single<UserProfile>();
        var levels = master.All<Master.ProducerLevel>().OrderBy(l => l.Level).ToList();
        var level = Progression.Level(master, profile.Exp);
        var next = levels.FirstOrDefault(l => l.Level == level + 1);
        var names = master.All<Master.Character>().ToDictionary(c => c.Id, c => c.LastName + " " + c.FirstName, StringComparer.Ordinal);
        var missions = tx.All<UserMission>().ToDictionary(m => m.MissionId, StringComparer.Ordinal);
        var steps = AchievementSteps();
        return new
        {
            producer = new { level, exp = profile.Exp, nextExp = next?.TotalExp, maxLevel = levels[^1].Level },
            contest = ContestProgress(tx),
            tasks = Tasks(tx),
            bonds = master.All<Master.Character>().Where(c => Progression.MaxBondLevel(master, c.Id) > 0).OrderBy(c => c.Order).Select(c => new
            {
                id = c.Id,
                name = names[c.Id],
                image = CharacterImage(c.Id),
                level = Progression.BondLevel(tx, c.Id),
                max = Progression.MaxBondLevel(master, c.Id),
                trueEnds = (tx.Find<UserCharacter>(c.Id)?.TrueEndProduceTypes ?? []).Select(TrueEndName).ToList(),
            }).ToList(),
            roads = idolRoad.Progress(tx).OrderBy(r => master.Find<Master.Character>(r.CharacterId)?.Order ?? 0).Select(r => new
            {
                towerId = r.TowerId,
                name = names.GetValueOrDefault(r.CharacterId, r.CharacterId),
                image = CharacterImage(r.CharacterId),
                floors = r.Floors,
                cleared = r.Cleared,
                stars = r.Stars,
            }).ToList(),
            achievements = master.All<Master.Achievement>()
                .Where(a => a.MissionType != MissionType.AbsoluteCharacterIdolAchievementCount && steps.Contains(a.Id))
                .GroupBy(a => a.CharacterId)
                .OrderBy(g => g.Key.Length == 0 ? 0 : 1).ThenBy(g => master.Find<Master.Character>(g.Key)?.Order ?? 0)
                .Select(g =>
                {
                    var done = g.Count(a => missions.TryGetValue(a.Id, out var m) && m.Progress >= steps[a.Id].Max());
                    var claimed = g.Count(a => missions.TryGetValue(a.Id, out var m) && steps[a.Id].All(t => m.ReceivedThresholds.Contains(t)));
                    return new { group = g.Key, image = g.Key.Length == 0 ? null : CharacterImage(g.Key), name = g.Key.Length == 0 ? "General" : names.GetValueOrDefault(g.Key, g.Key), total = g.Count(), done, claimed };
                }).ToList(),
        };
    }

    private object ContestProgress(UserTransaction tx)
    {
        var row = tx.Single<UserPvpRate>();
        var top = contest.Top(tx);
        return new
        {
            grade = (int)row.Grade,
            best = (int)row.BestGrade,
            max = (int)Misuzu.Server.Contests.Contest.TopGrade,
            open = top.StatusType == PvpRateSeasonStatusType.InTerm,
            rate = top.Rate,
            rank = top.Rank,
        };
    }

    private object Tasks(UserTransaction tx)
    {
        var rows = tx.All<UserMission>().ToDictionary(m => m.MissionId, StringComparer.Ordinal);
        var active = missions.ActiveMainTasks(tx);
        return master.All<Master.MainTaskGroup>().OrderBy(g => g.Order).Select(g =>
        {
            var tasks = missions.MainTasks.Values.Where(t => t.MainTaskGroupId == g.Id).OrderBy(t => t.Number).ToList();
            var current = tasks.FirstOrDefault(t => active.Contains(t.MissionId));
            var row = current is null ? null : rows.GetValueOrDefault(current.MissionId);
            return new
            {
                id = g.Id,
                title = g.Title,
                total = tasks.Count,
                cleared = tasks.Count(t => rows.TryGetValue(t.MissionId, out var m) && m.ReceivedThresholds.Count > 0),
                current = current is null ? null : new
                {
                    number = current.Number,
                    description = current.Description.Replace("{threshold}", current.Threshold.ToString()),
                    progress = Math.Min(row?.Progress ?? 0, current.Threshold),
                    threshold = current.Threshold,
                },
            };
        }).ToList();
    }

    private void CompleteTask(UserTransaction tx, string group)
    {
        var active = missions.ActiveMainTasks(tx);
        var task = missions.MainTasks.Values.FirstOrDefault(t => t.MainTaskGroupId == group && active.Contains(t.MissionId))
            ?? throw new ArgumentException($"task group {group} has no task left");
        missions.CompleteMainTask(tx, task.MissionId);
    }

    private void ClearTasks(UserTransaction tx, string group, int number)
    {
        var tasks = missions.MainTasks.Values.Where(t => t.MainTaskGroupId == group).OrderBy(t => t.Number).ToList();
        if (tasks.Count == 0)
        {
            throw new ArgumentException($"task group {group} does not exist");
        }
        if (number < 1 || number > tasks[^1].Number)
        {
            throw new ArgumentException($"task number must be 1-{tasks[^1].Number}");
        }
        foreach (var task in tasks.Where(t => t.Number <= number))
        {
            missions.ClearMainTask(tx, task.MissionId);
        }
    }

    private static string TrueEndName(ProduceType type) => type switch
    {
        ProduceType.FirstStar => "First Star",
        ProduceType.NextIdolAudition => "N.I.A",
        ProduceType.HatsuboshiIdolFestival => "H.I.F",
        _ => type.ToString(),
    };

    private int SetBond(UserTransaction tx, string characterId, int level)
    {
        var rewards = 0;
        foreach (var read in Progression.SetBondLevel(tx, master, characterId, level))
        {
            foreach (var reward in Progression.BondRewards(master, characterId, read))
            {
                missions.GrantReward(tx, reward);
                rewards++;
            }
        }
        return rewards;
    }

    private void MaxAllBonds(UserTransaction tx)
    {
        foreach (var character in master.All<Master.Character>())
        {
            var max = Progression.MaxBondLevel(master, character.Id);
            if (max > 0 && Progression.BondLevel(tx, character.Id) < max)
            {
                SetBond(tx, character.Id, max);
            }
        }
    }

    private void CompleteAchievements(UserTransaction tx, string group)
    {
        var steps = AchievementSteps();
        var now = tx.Now.ToUnixTimeMilliseconds();
        var targets = master.All<Master.Achievement>()
            .Where(a => a.MissionType != MissionType.AbsoluteCharacterIdolAchievementCount && steps.Contains(a.Id) && (group == "*" || a.CharacterId == group))
            .ToList();
        if (targets.Count == 0)
        {
            throw new ArgumentException($"no achievements in group {group}");
        }
        foreach (var achievement in targets)
        {
            var top = steps[achievement.Id].Max();
            var row = tx.Find<UserMission>(achievement.Id) ?? new UserMission { MissionId = achievement.Id };
            if (row.Progress >= top)
            {
                continue;
            }
            if (row.FirstThresholdClearTime == 0)
            {
                row.FirstThresholdClearTime = now;
            }
            row.Progress = top;
            tx.Put(row);
        }
        tx.MissionRefresh = true;
    }

    private ILookup<string, long> AchievementSteps()
    {
        return master.All<Master.AchievementProgress>().ToLookup(p => p.AchievementId, p => (long)p.Threshold, StringComparer.Ordinal);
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
            .Select(i => new { id = i.Id, name = i.Name, image = ItemImage(i), type = i.Type.ToString(), description = i.Description, quantity = owned.GetValueOrDefault(i.Id) })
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
                    image = CardImage(c.AssetId + "_0"),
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
                    image = CardImage(c.AssetId),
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
        if (all || what == "contest")
        {
            Misuzu.Server.Contests.Contest.ResetPlays(tx);
        }
        if (all || what == "circle")
        {
            Misuzu.Server.Social.Guilds.ResetWaits(tx);
        }
        if (!all && what is not ("loginBonus" or "freeRetry" or "gacha" or "contest" or "circle"))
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
