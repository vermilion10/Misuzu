using System.Text.RegularExpressions;
using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Daily;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Road;

public sealed partial class IdolRoad(MasterStore master, ReplayStore replay, Missions missions, Social.ProducerRankings rankings, Random random)
{
    private const string FloorTable = "TowerFloor";
    private const string RunTable = "TowerRun";
    private const string RankRewardTable = "TowerRankReward";
    private const string TemplateCharacter = "amao";
    private const int TemplateBaseLine = 850;
    private const int TemplateBaseTotal = 3754;
    private const int BaseScore = 10;

    private static readonly string[] ExamTypes = ["exam_parameter_buff", "exam_lesson_buff", "exam_review", "exam_card_play_aggressive", "exam_concentration", "exam_full_power"];

    private Index? _index;

    private Index Data => _index ??= new Index(master, replay);

    private Master.Setting Setting => master.All<Master.Setting>().First();

    public TowerTopResponse Top(UserTransaction tx)
    {
        var response = new TowerTopResponse();
        foreach (var tower in Data.Towers)
        {
            var row = tx.Find<UserTower>(tower.Id);
            var cleared = row?.ClearLayerCount ?? 0;
            var received = row?.ReceivedLayerCount ?? 0;
            response.Towers.Add(new TowerTopResponse.Types.Tower
            {
                Id = tower.Id,
                LayerCount = Floors(tower),
                HasLayerCountReward = FloorRewards(tower).Keys.Any(n => n > received && n <= cleared),
            });
        }
        var previous = ReceivedRank(tx);
        response.PreviousTotalClearRank = previous;
        if (master.All<Master.TowerTotalClearRankReward>().Where(r => r.Rank > previous).MinBy(r => r.Rank) is { } next)
        {
            response.NextTotalClearRank = next.Rank;
            response.NextReward = next.Reward;
        }
        else
        {
            response.NextTotalClearRank = previous;
        }
        response.TowerRankingSeasons.AddRange(Seasons(tx.Now));
        return response;
    }

    public TowerListLayersResponse ListLayers(UserTransaction tx, string towerId)
    {
        var tower = Tower(towerId);
        if (tx.Find<UserTower>(tower.Id) is null)
        {
            tx.Put(Row(tx, tower));
        }
        var ranks = Ranks(tx, tower);
        var rewards = FloorRewards(tower);
        var response = new TowerListLayersResponse();
        for (var number = 1; number <= Floors(tower); number++)
        {
            var layer = new TowerListLayersResponse.Types.TowerLayer { Number = number, ClearRank = ranks[number - 1], UnlockConditionSetId = UnlockCondition(tower, number) };
            layer.Ranks.AddRange(StarRanks(number));
            if (rewards.TryGetValue(number, out var floorRewards))
            {
                layer.Rewards.AddRange(floorRewards);
            }
            response.Layers.Add(layer);
        }
        response.TowerRankingSeasons.AddRange(Seasons(tx.Now));
        return response;
    }

    public TowerGetLayerResponse GetLayer(UserTransaction tx, string towerId, int number)
    {
        var tower = Tower(towerId);
        CheckFloor(tower, number);
        var config = Config(tower, number);
        var baseLine = config is null ? TemplateBaseLine : (int)Math.Round((config.Vocal + config.Dance + config.Visual) * (double)TemplateBaseLine / TemplateBaseTotal / 50) * 50;
        var stage = $"stage_{number:000}";
        var response = new TowerGetLayerResponse
        {
            MaxSubMemoryCount = MaxSubMemories(number),
            RankingHighestScore = HighestScore(tx, tower, number),
            BgmAssetId = Data.Layout.BgmAssetId,
            WinTimelineAssetId = Data.Layout.WinTimelineAssetId,
            LoseTimelineAssetId = Data.Layout.LoseTimelineAssetId,
            ExamTimelineAssetId = Data.Layout.ExamTimelineAssetId,
        };
        foreach (var type in ExamTypes)
        {
            var npc = $"p_npc_group-tower_001-{tower.CharacterId}-{type}-{stage}";
            if (!Data.NpcGroups.Contains(npc))
            {
                continue;
            }
            response.Exams.Add(new TowerGetLayerResponse.Types.Exam
            {
                ExamEffectType = EffectType(type),
                ParameterBaseLine = baseLine,
                BaseScore = BaseScore,
                ProduceExamGimmickEffectGroupId = Data.Gimmicks.GetValueOrDefault($"{type}-{stage}", ""),
                ProduceExamBattleConfigId = config?.Id ?? "",
                ProduceExamBattleNpcGroupId = npc,
            });
        }
        return response;
    }

    public TowerUpdateMemoryDeckResponse UpdateMemoryDeck(UserTransaction tx, TowerUpdateMemoryDeckRequest request)
    {
        var tower = Tower(request.TowerId);
        if (request.MemoryIds.Count > 1 + MaxSubMemories(Floors(tower)) || request.MemoryIds.Distinct().Count() != request.MemoryIds.Count)
        {
            throw GameErrorException.Invalid($"tower deck of {request.MemoryIds.Count}");
        }
        foreach (var id in request.MemoryIds)
        {
            _ = tx.Find<UserMemory>(id) ?? throw GameErrorException.NotFound($"memory {id}");
        }
        var row = Row(tx, tower);
        row.UserMemoryIds.Clear();
        row.UserMemoryIds.AddRange(request.MemoryIds);
        tx.Put(row);
        return new TowerUpdateMemoryDeckResponse();
    }

    public TowerStartResponse Start(UserTransaction tx, TowerStartRequest request)
    {
        var tower = Tower(request.TowerId);
        CheckFloor(tower, request.Number);
        var row = Row(tx, tower);
        if (request.Number > row.ClearLayerCount + 1)
        {
            throw GameErrorException.Invalid($"tower {tower.Id} floor {request.Number} is locked");
        }
        if (row.UserMemoryIds.Count == 0)
        {
            throw GameErrorException.Invalid($"tower {tower.Id} has no memories");
        }
        var memories = row.UserMemoryIds.Take(1 + MaxSubMemories(request.Number))
            .Select(id => tx.Find<UserMemory>(id) ?? throw GameErrorException.NotFound($"memory {id}")).ToList();
        var main = memories[0];
        var subs = memories.Skip(1).ToList();
        var subParameter = Setting.ExamBattleSubMemoryParameterPermil;
        var subStamina = Setting.ExamBattleSubMemoryStaminaPermil;
        long Milli(Func<UserMemory, int> stat) => stat(main) * 1000L + subs.Sum(m => (long)stat(m) * subParameter);
        var scoreId = Config(tower, request.Number)?.ProduceExamBattleScoreConfigId ?? "";
        var response = new TowerStartResponse
        {
            Seed = random.Next(1, int.MaxValue),
            IdolCardId = main.IdolCardId,
            MaxStamina = main.Stamina + subs.Sum(m => m.Stamina * subStamina / 1000),
            VocalPermil = 1000 + Curve(scoreId, Milli(m => m.Vocal), c => c.VocalPermil),
            DancePermil = 1000 + Curve(scoreId, Milli(m => m.Dance), c => c.DancePermil),
            VisualPermil = 1000 + Curve(scoreId, Milli(m => m.Visual), c => c.VisualPermil),
        };
        response.ProduceCards.AddRange(Deck(tx, memories));
        response.ProduceItemIds.AddRange(main.ExamBattleProduceItemIds);
        tx.PutLocal(RunTable, new StringValue { Value = $"{tower.Id}|{request.Number}|{response.Seed}" }, "current");
        KeepDeck(tx, memories);
        return response;
    }

    public TowerEndResponse End(UserTransaction tx, TowerEndRequest request)
    {
        var run = tx.FindLocal<StringValue>(RunTable, "current")?.Value.Split('|');
        if (run is not { Length: 3 } || run[2] != request.Seed.ToString())
        {
            throw GameErrorException.Invalid($"tower end for unknown seed {request.Seed}");
        }
        var tower = Tower(run[0]);
        var number = int.Parse(run[1]);
        tx.PutLocal(RunTable, new StringValue(), "current");
        var stars = Stars(number, request.Result);
        var ranks = Ranks(tx, tower);
        var before = ranks[number - 1];
        var response = new TowerEndResponse();
        if (stars > before)
        {
            var starRanks = StarRanks(number);
            for (var star = before + 1; star <= stars; star++)
            {
                if (starRanks[star - 1].Reward is { ResourceType: not ResourceType.Unknown } reward)
                {
                    response.Results.Add(missions.GrantReward(tx, reward));
                }
            }
            ranks[number - 1] = stars;
            for (var i = 0; i < ranks.Length; i++)
            {
                tx.PutLocal(FloorTable, new Int32Value { Value = ranks[i] }, tower.Id, i + 1);
            }
            var row = Row(tx, tower);
            row.TotalClearRank = ranks.Sum();
            row.ClearLayerCount = Math.Max(row.ClearLayerCount, number);
            tx.Put(row);
            tx.MissionRefresh = true;
        }
        if (request.Result.Rank > 0)
        {
            KeepBest(tx, tower, number, stars, request.Result.Score);
        }
        if (request.Result.Rank > 0 && Row(tx, tower).UserMemoryIds.FirstOrDefault() is { } memory)
        {
            response.ProducerRankingResult = rankings.FinishTower(tx, tower.Id, tower.CharacterId, number, tx.Find<UserMemory>(memory)?.IdolCardId ?? "", request.Result.Score);
        }
        return response;
    }

    public TowerReceiveLayerCountRewardResponse ReceiveLayerCountReward(UserTransaction tx, TowerReceiveLayerCountRewardRequest request)
    {
        var tower = Tower(request.TargetTowerId);
        var row = Row(tx, tower);
        var target = Math.Min(request.TargetNumber, row.ClearLayerCount);
        var response = new TowerReceiveLayerCountRewardResponse();
        foreach (var (number, rewards) in FloorRewards(tower).Where(r => r.Key > row.ReceivedLayerCount && r.Key <= target).OrderBy(r => r.Key))
        {
            response.Result.AddRange(rewards.Select(r => missions.GrantReward(tx, r)));
        }
        if (target > row.ReceivedLayerCount)
        {
            row.ReceivedLayerCount = target;
            tx.Put(row);
        }
        return response;
    }

    public TowerReceiveTotalClearRankRewardResponse ReceiveTotalClearRankReward(UserTransaction tx, int targetRank)
    {
        var total = tx.All<UserTower>().Sum(t => t.TotalClearRank);
        var received = ReceivedRank(tx);
        var response = new TowerReceiveTotalClearRankRewardResponse();
        foreach (var reward in master.All<Master.TowerTotalClearRankReward>().Where(r => r.Rank > received && r.Rank <= Math.Min(targetRank, total)).OrderBy(r => r.Rank))
        {
            response.Result.Add(missions.GrantReward(tx, reward.Reward));
            received = reward.Rank;
        }
        tx.PutLocal(RankRewardTable, new Int32Value { Value = received }, "received");
        return response;
    }

    public sealed record RoadProgress(string TowerId, string CharacterId, int Floors, int Cleared, int Stars);

    public List<RoadProgress> Progress(UserTransaction tx)
    {
        return Data.Towers.Where(t => Floors(t) > 0).Select(t =>
        {
            var ranks = Ranks(tx, t);
            return new RoadProgress(t.Id, t.CharacterId, ranks.Length, ranks.Count(r => r > 0), ranks.Sum());
        }).ToList();
    }

    public List<Common.RewardResult> SetCleared(UserTransaction tx, string towerId, int cleared)
    {
        var tower = Tower(towerId);
        var count = Floors(tower);
        if (cleared < 0 || cleared > count)
        {
            throw GameErrorException.Invalid($"{tower.Id} has {count} floors, not {cleared}");
        }
        var ranks = Ranks(tx, tower);
        var results = new List<Common.RewardResult>();
        for (var i = 0; i < count; i++)
        {
            var target = i < cleared ? 3 : 0;
            if (target > ranks[i])
            {
                var starRanks = StarRanks(i + 1);
                for (var star = ranks[i] + 1; star <= target && star <= starRanks.Count; star++)
                {
                    if (starRanks[star - 1].Reward is { ResourceType: not ResourceType.Unknown } reward)
                    {
                        results.Add(missions.GrantReward(tx, reward));
                    }
                }
            }
            ranks[i] = target;
            tx.PutLocal(FloorTable, new Int32Value { Value = target }, tower.Id, i + 1);
        }
        var row = Row(tx, tower);
        row.TotalClearRank = ranks.Sum();
        row.ClearLayerCount = cleared;
        tx.Put(row);
        tx.MissionRefresh = true;
        return results;
    }

    public static long CharacterStars(UserTransaction tx, string characterId)
    {
        return tx.All<UserTower>().Where(t => t.TowerId.EndsWith("-" + characterId, StringComparison.Ordinal)).Sum(t => (long)t.TotalClearRank);
    }

    private int ReceivedRank(UserTransaction tx)
    {
        return tx.FindLocal<Int32Value>(RankRewardTable, "received")?.Value ?? Data.RecordedReceivedRank;
    }

    private Master.Tower Tower(string towerId)
    {
        return Data.Towers.FirstOrDefault(t => t.Id == towerId) ?? throw GameErrorException.NotFound($"tower {towerId}");
    }

    private int Floors(Master.Tower tower) => Data.FloorCounts.GetValueOrDefault(tower.CharacterId);

    private void CheckFloor(Master.Tower tower, int number)
    {
        if (number < 1 || number > Floors(tower))
        {
            throw GameErrorException.Invalid($"tower {tower.Id} floor {number}");
        }
    }

    private UserTower Row(UserTransaction tx, Master.Tower tower)
    {
        var row = tx.Find<UserTower>(tower.Id) ?? new UserTower { TowerId = tower.Id };
        row.LayerCount = Floors(tower);
        return row;
    }

    private int[] Ranks(UserTransaction tx, Master.Tower tower)
    {
        var count = Floors(tower);
        var stored = Enumerable.Range(1, count).Select(n => tx.FindLocal<Int32Value>(FloorTable, tower.Id, n)).ToList();
        if (stored.Any(s => s is not null))
        {
            return stored.Select(s => s?.Value ?? 0).ToArray();
        }
        if (Data.RecordedRanks.TryGetValue(tower.Id, out var recorded))
        {
            return Enumerable.Range(0, count).Select(i => i < recorded.Length ? recorded[i] : 0).ToArray();
        }
        var row = tx.Find<UserTower>(tower.Id);
        var ranks = new int[count];
        var cleared = Math.Min(row?.ClearLayerCount ?? 0, count);
        var left = row?.TotalClearRank ?? 0;
        for (var i = 0; i < cleared; i++)
        {
            ranks[i] = 1;
            left--;
        }
        for (var i = 0; i < cleared && left > 0; i++)
        {
            var add = Math.Min(2, left);
            ranks[i] += add;
            left -= add;
        }
        return ranks;
    }

    private List<TowerListLayersResponse.Types.TowerLayerRank> StarRanks(int number)
    {
        if (Data.RecordedStarRanks.TryGetValue(number, out var recorded))
        {
            return recorded.Select(r => r.Clone()).ToList();
        }
        return
        [
            new() { Rank = 1, ExamBattleRank = 3, Reward = new Common.Reward { ResourceType = ResourceType.JewelTotal, Quantity = 50 } },
            new() { Rank = 2, ExamBattleRank = 2, Reward = new Common.Reward() },
            new() { Rank = 3, ExamBattleRank = 1, Reward = new Common.Reward { ResourceType = ResourceType.JewelTotal, Quantity = 50 } },
        ];
    }

    private int Stars(int number, Common.ExamBattleResult result)
    {
        var stars = 0;
        foreach (var rank in StarRanks(number).OrderBy(r => r.Rank))
        {
            var placed = result.Rank > 0 && result.Rank <= rank.ExamBattleRank;
            var triggered = rank.ExamTriggerCounts.All(t => result.ExamTriggerCounts.Any(c => c.ProduceExamTriggerId == t.ProduceExamTriggerId && c.Count >= t.Count));
            if (placed && triggered)
            {
                stars = rank.Rank;
            }
        }
        return stars;
    }

    private static int MaxSubMemories(int number) => number <= 10 ? 1 : number <= 20 ? 2 : 3;

    private string UnlockCondition(Master.Tower tower, int number)
    {
        var id = number switch
        {
            11 => $"cd-dearness_level-{tower.CharacterId}-10",
            16 => $"cd_tower_open_{tower.CharacterId}_stage16",
            _ => "",
        };
        return id.Length > 0 && Data.ConditionSets.Contains(id) ? id : "";
    }

    private Dictionary<int, List<Common.Reward>> FloorRewards(Master.Tower tower)
    {
        return Data.FloorRewards.GetValueOrDefault(tower.CharacterId) ?? [];
    }

    private Master.ProduceExamBattleConfig? Config(Master.Tower tower, int number)
    {
        if (number > Data.Template.Count)
        {
            return null;
        }
        var template = Data.Template[number - 1];
        var order = Data.StatOrders.GetValueOrDefault(tower.CharacterId);
        if (order is null || tower.CharacterId == TemplateCharacter)
        {
            return template;
        }
        int[] Rotate(int vocal, int dance, int visual)
        {
            var ranked = new[] { vocal, visual, dance };
            var values = new int[3];
            for (var i = 0; i < 3; i++)
            {
                values[order[i]] = ranked[i];
            }
            return values;
        }
        var normal = Rotate(template.Vocal, template.Dance, template.Visual);
        var excellent = Rotate(template.VocalExcellent, template.DanceExcellent, template.VisualExcellent);
        var id = $"p_exam_battle_config-tower_001-{normal[0]}_{normal[1]}_{normal[2]}-{excellent[0]}_{excellent[1]}_{excellent[2]}-turn_{template.Turn}";
        return master.All<Master.ProduceExamBattleConfig>().FirstOrDefault(c => c.Id == id) ?? template;
    }

    private int Curve(string scoreConfigId, long parameterMilli, Func<Master.ProduceExamBattleScoreConfig, int> permil)
    {
        var points = Data.ScoreCurves.GetValueOrDefault(scoreConfigId);
        if (points is null || points.Count == 0)
        {
            return 0;
        }
        for (var i = 1; i < points.Count; i++)
        {
            if (parameterMilli <= points[i].Parameter * 1000L)
            {
                var (x0, y0, x1, y1) = (points[i - 1].Parameter * 1000L, permil(points[i - 1]), points[i].Parameter * 1000L, permil(points[i]));
                return y0 + (int)Math.Round((double)(y1 - y0) * (parameterMilli - x0) / Math.Max(1, x1 - x0));
            }
        }
        return permil(points[^1]);
    }

    private List<Common.ProduceCard> Deck(UserTransaction tx, List<UserMemory> memories)
    {
        var converted = tx.All<UserProduceCardConversion>().Where(c => c.Enable).Select(c => c.BeforeProduceCardId).ToHashSet(StringComparer.Ordinal);
        var cards = new List<Common.ProduceCard>();
        foreach (var card in memories.SelectMany(m => m.ExamBattleProduceCards))
        {
            if (!converted.Contains(card.Id) && cards.All(c => c.Id != card.Id))
            {
                cards.Add(card.Clone());
            }
        }
        var idolCard = master.All<Master.IdolCard>().FirstOrDefault(c => c.Id == memories[0].IdolCardId);
        var initial = idolCard is null ? null : master.All<Master.ExamInitialDeck>().FirstOrDefault(d => d.Id == idolCard.ExamInitialDeckId);
        if (initial is not null)
        {
            cards.AddRange(initial.ProduceCardIds.Select(id => new Common.ProduceCard { Id = id }));
        }
        return cards;
    }

    private static ProduceExamEffectType EffectType(string type)
    {
        var name = string.Concat(type.Split('_').Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        return System.Enum.TryParse<ProduceExamEffectType>(name, out var value) ? value : ProduceExamEffectType.Unknown;
    }

    [GeneratedRegex(@"ステージ(\d+)をクリア")]
    private static partial Regex StageClear();

    private sealed class Index
    {
        public Index(MasterStore master, ReplayStore replay)
        {
            Towers = master.All<Master.Tower>().OrderBy(t => t.Id, StringComparer.Ordinal).ToList();
            NpcGroups = master.All<Master.ProduceExamBattleNpcGroup>().Select(g => g.Id).Where(id => id.StartsWith("p_npc_group-tower_001-", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
            FloorCounts = NpcGroups.Select(id => id.Split('-')).GroupBy(p => p[2]).ToDictionary(g => g.Key, g => g.Max(p => int.Parse(p[^1].Replace("stage_", ""))), StringComparer.Ordinal);
            Gimmicks = master.All<Master.ProduceExamGimmickEffectGroup>().Select(g => g.Id).Where(id => id.StartsWith("p_exam_gimmick-tower_001-", StringComparison.Ordinal)).Distinct()
                .Select(id => (Key: Regex.Replace(id["p_exam_gimmick-tower_001-".Length..], @"-\d{4}-stage", "-stage"), Id: id))
                .GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.Max(x => x.Id)!, StringComparer.Ordinal);
            ConditionSets = master.All<Master.ConditionSet>().Select(c => c.Id).Where(id => id.Contains("tower") || id.Contains("dearness_level")).ToHashSet(StringComparer.Ordinal);
            ScoreCurves = master.All<Master.ProduceExamBattleScoreConfig>().Where(c => c.Id.Contains("tower_001")).GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.OrderBy(c => c.Parameter).ToList(), StringComparer.Ordinal);
            var configs = master.All<Master.ProduceExamBattleConfig>().Where(c => c.Id.StartsWith("p_exam_battle_config-tower_001-", StringComparison.Ordinal)).ToList();
            Template = Sequence(configs);
            StatOrders = master.All<Master.IdolCard>().GroupBy(c => c.CharacterId)
                .Select(g => (g.Key, Type: g.Select(c => c.IdolCardLevelLimitId).GroupBy(t => string.Join('-', t.Split('-')[^2..])).MaxBy(t => t.Count())?.Key))
                .Where(x => x.Type is not null).ToDictionary(x => x.Key, x => Order(x.Type!), StringComparer.Ordinal);
            FloorRewards = new Dictionary<string, Dictionary<int, List<Common.Reward>>>(StringComparer.Ordinal);
            foreach (var (characterId, description, reward) in master.All<Master.Costume>().Select(c => (c.CharacterId, c.Description, new Common.Reward { ResourceType = ResourceType.Costume, ResourceId = c.Id, Quantity = 1 }))
                .Concat(master.All<Master.CostumeHead>().Select(c => (c.CharacterId, c.Description, new Common.Reward { ResourceType = ResourceType.CostumeHead, ResourceId = c.Id, Quantity = 1 }))))
            {
                if (description.Contains("アイドルへの道") && StageClear().Match(description) is { Success: true } match)
                {
                    var floors = FloorRewards.TryGetValue(characterId, out var f) ? f : FloorRewards[characterId] = [];
                    var number = int.Parse(match.Groups[1].Value);
                    (floors.TryGetValue(number, out var list) ? list : floors[number] = []).Add(reward);
                }
            }
            if (replay.Find("/client.api.Tower/Top") is TowerTopResponse top)
            {
                RecordedSeason = top.TowerRankingSeasons.Select(s => s.StartTime).DefaultIfEmpty(0).Max();
                RecordedReceivedRank = top.PreviousTotalClearRank;
            }
            if (replay.Find("/client.api.Tower/GetLayer") is TowerGetLayerResponse layer)
            {
                Layout = layer;
            }
            if (replay.Find("/client.api.Tower/ListLayers", new TowerListLayersRequest { TowerId = $"tower_001-{TemplateCharacter}" }) is TowerListLayersResponse layers)
            {
                RecordedRanks[$"tower_001-{TemplateCharacter}"] = layers.Layers.OrderBy(l => l.Number).Select(l => l.ClearRank).ToArray();
                foreach (var l in layers.Layers)
                {
                    RecordedStarRanks[l.Number] = l.Ranks.ToList();
                }
            }
        }

        public List<Master.Tower> Towers { get; }
        public HashSet<string> NpcGroups { get; }
        public Dictionary<string, int> FloorCounts { get; }
        public Dictionary<string, string> Gimmicks { get; }
        public HashSet<string> ConditionSets { get; }
        public Dictionary<string, List<Master.ProduceExamBattleScoreConfig>> ScoreCurves { get; }
        public List<Master.ProduceExamBattleConfig> Template { get; }
        public Dictionary<string, int[]> StatOrders { get; }
        public Dictionary<string, Dictionary<int, List<Common.Reward>>> FloorRewards { get; }
        public long RecordedSeason { get; }
        public int RecordedReceivedRank { get; }
        public TowerGetLayerResponse Layout { get; } = new();
        public Dictionary<string, int[]> RecordedRanks { get; } = new(StringComparer.Ordinal);
        public Dictionary<int, List<TowerListLayersResponse.Types.TowerLayerRank>> RecordedStarRanks { get; } = [];

        private static int[] Order(string type)
        {
            var stats = new List<string> { "vo", "da", "vi" };
            var parts = type.Split('-');
            var ranked = new[] { parts[0], parts[1], stats.First(s => s != parts[0] && s != parts[1]) };
            return ranked.Select(s => stats.IndexOf(s)).ToArray();
        }

        private static List<Master.ProduceExamBattleConfig> Sequence(List<Master.ProduceExamBattleConfig> configs)
        {
            static (int, int, int) Ratio(Master.ProduceExamBattleConfig c)
            {
                var total = Math.Max(1, c.Vocal + c.Dance + c.Visual);
                return ((int)Math.Round(c.Vocal * 20.0 / total), (int)Math.Round(c.Dance * 20.0 / total), (int)Math.Round(c.Visual * 20.0 / total));
            }
            var profile = (9, 3, 8);
            return configs.Where(c => Ratio(c) == profile)
                .OrderBy(c => c.Vocal + c.Dance + c.Visual)
                .ThenBy(c => c.Turn)
                .ToList();
        }
    }
}
