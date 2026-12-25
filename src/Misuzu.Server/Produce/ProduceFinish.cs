using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class ProduceFinish
{
    private const string RerollItemId = "item-produce-reroll-memory-001";
    private const string EnhancePointItemId = "item-support_card_enhance_point";
    private const int ResultExp = 50;
    private const int MemoryExchangeBaseQuantity = 20;
    private const string GrowthPanelPointItemId = "item-produce-produce_growth_panel_sheet_point-hif";
    private const int GrowthPanelPointQuantity = 30;

    public static Common.Memory End(ProduceRun run, string userMemoryId, bool defaultImage)
    {
        var p = run.Progress;
        if (p.Status != ProduceProgressStatus.End)
        {
            throw GameErrorException.Invalid($"end while {p.Status}");
        }
        if (userMemoryId.Length == 0)
        {
            throw GameErrorException.Invalid("missing memory id");
        }
        var memory = MemoryRoll.Roll(run, userMemoryId, defaultImage);
        if (memory.AssetId.Length == 0)
        {
            memory.ImagePath = State.PhotoStorage.MemoryPath(run.Transaction.Single<User>().PublicUserId, userMemoryId);
        }
        p.ResultMemory = memory;
        p.Status = ProduceProgressStatus.Result;
        return memory;
    }

    public static Common.SelectionMemory EndSelection(ProduceRun run, string userMemoryId)
    {
        var p = run.Progress;
        if (p.Status != ProduceProgressStatus.End)
        {
            throw GameErrorException.Invalid($"end while {p.Status}");
        }
        if (userMemoryId.Length == 0)
        {
            throw GameErrorException.Invalid("missing memory id");
        }
        var memory = SelectionMemories.Create(run, userMemoryId);
        p.Status = ProduceProgressStatus.Result;
        return memory;
    }

    public static void Reroll(ProduceRun run)
    {
        var p = run.Progress;
        if (p.Status != ProduceProgressStatus.Result)
        {
            throw GameErrorException.Invalid($"memory reroll while {p.Status}");
        }
        var rerolls = run.Transaction.All<UserProduceRerollMemory>();
        var limit = run.Master.All<Master.Setting>().First().ProduceMemoryRerollCount;
        if (rerolls.Count >= limit)
        {
            throw GameErrorException.Invalid("memory reroll limit reached");
        }
        Inventory.Consume(run.Transaction, RerollItemId, 1);
        var memory = MemoryRoll.Roll(run, p.ResultMemory.UserMemoryId, false);
        memory.AssetId = p.ResultMemory.AssetId;
        memory.ImagePath = p.ResultMemory.ImagePath;
        run.Transaction.Put(new UserProduceRerollMemory { Number = rerolls.Count + 1, ResultMemory = memory });
    }

    public static List<Common.RewardResult> Result(ProduceRun run, ProduceResultRequest request)
    {
        var p = run.Progress;
        var tx = run.Transaction;
        if (p.Status != ProduceProgressStatus.Result)
        {
            throw GameErrorException.Invalid($"result while {p.Status}");
        }
        var selection = SelectionMemories.IsSelection(run);
        var memory = selection
            ? new Common.Memory { Grade = MemoryRoll.Grade(run, p.ProduceScore), PlanType = RewardPools.PlanType(run), Vocal = p.Vocal, Dance = p.Dance, Visual = p.Visual }
            : request.MemoryNumber == 0
            ? p.ResultMemory
            : tx.All<UserProduceRerollMemory>().FirstOrDefault(r => r.Number == request.MemoryNumber)?.ResultMemory
              ?? throw GameErrorException.NotFound($"memory {request.MemoryNumber}");
        var cleared = !p.IsFailedProduce;
        var rewards = new List<Common.RewardResult>();
        string[] group = [p.ProduceGroupId], produce = [p.ProduceId], characterIds = [p.CharacterId], card = [p.IdolCardId];
        tx.Track(MissionType.IncrementProduceCharacterPlayCount, 1, group, produce, characterIds);
        tx.Track(MissionType.IncrementProduceIdolCardPlayCount, 1, group, produce, card, memory.Grade);
        tx.Track(MissionType.IncrementProduceTotalScore, p.ProduceScore, group, produce);
        if (cleared)
        {
            tx.Track(MissionType.IncrementProduceClearCount, 1, group, produce, null, memory.Grade);
            tx.Track(MissionType.IncrementProduceCharacterClearCount, 1, group, produce, characterIds, memory.Grade);
            tx.Track(MissionType.IncrementProduceIdolCardClearCount, 1, group, produce, card, memory.Grade);
        }
        tx.MissionRefresh = true;
        Bonds.Evaluate(run, memory.Grade, true);

        if (!selection)
        {
            ProduceHistories.Save(run, memory);
            if (!request.IsMemoryExchanged)
            {
                tx.Put(ToUserMemory(run, memory, request));
            }
        }

        rewards.Add(Progression.AddExp(tx, run.Master, ResultExp));
        var profile = tx.Single<UserProfile>();

        var grade = memory.Grade;
        var step = (int)grade - (int)ResultGrade.APlus;
        rewards.Add(Grants.Item(tx, EnhancePointItemId, Math.Max(100, 700 + 25 * step)));
        rewards.Add(Grants.Item(tx, "item-limitovermaterial-1", grade >= ResultGrade.S ? 80 : Math.Max(10, 75 + 5 * step)));
        rewards.Add(Grants.Item(tx, "item-limitovermaterial-2", grade >= ResultGrade.S ? 20 : Math.Max(1, 19 + step)));
        var exchange = run.Master.All<Master.MemoryExchangeItem>().FirstOrDefault(e => e.PlanType == memory.PlanType);
        if (exchange is not null)
        {
            var extra = request.IsMemoryExchanged ? run.Master.All<Master.MemoryExchangeItemQuantity>().FirstOrDefault(q => q.Grade == grade)?.Quantity ?? 0 : 0;
            rewards.Add(Grants.Item(tx, exchange.ItemId, MemoryExchangeBaseQuantity + extra));
        }
        rewards.AddRange(PlanMaterials(run, memory, grade));

        if (Hif.Is(run))
        {
            rewards.Add(Grants.Item(tx, GrowthPanelPointItemId, GrowthPanelPointQuantity));
        }

        var fans = 700 + p.ProduceScore * 34 / 100;
        var character = tx.Find<UserCharacter>(p.CharacterId) ?? new UserCharacter { CharacterId = p.CharacterId };
        rewards.Add(new Common.RewardResult { ResourceType = ResourceType.FanCount, ResourceId = p.CharacterId, Quantity = fans, BeforeQuantity = character.FanCount, AfterQuantity = character.FanCount + fans });
        character.FanCount += fans;
        profile.TotalFanCount += fans;
        tx.Put(character);
        tx.Put(profile);

        UpdateRecords(run, cleared);
        p.Status = ProduceProgressStatus.Finished;
        return rewards;
    }

    private static IEnumerable<Common.RewardResult> PlanMaterials(ProduceRun run, Common.Memory memory, ResultGrade grade)
    {
        var letter = memory.PlanType switch
        {
            ProducePlanType.Plan1 => "a",
            ProducePlanType.Plan2 => "b",
            ProducePlanType.Plan3 => "c",
            _ => null,
        };
        if (letter is null)
        {
            yield break;
        }
        var total = grade >= ResultGrade.SPlus ? 23 + ((int)grade - (int)ResultGrade.SPlus) : Math.Max(2, 18 + 2 * ((int)grade - (int)ResultGrade.APlus));
        var top = new[] { (Number: 1, Value: memory.Vocal), (Number: 2, Value: memory.Dance), (Number: 3, Value: memory.Visual) }
            .OrderByDescending(s => s.Value).Take(2).ToArray();
        var sum = Math.Max(1, top.Sum(s => s.Value));
        var first = Math.Max(1, (int)Math.Round((double)total * top[0].Value / sum));
        foreach (var (number, quantity) in new[] { (top[0].Number, first), (top[1].Number, Math.Max(1, total - first)) }.OrderBy(t => t.Item1))
        {
            yield return Grants.Item(run.Transaction, $"item-limitovermaterial-2-{letter}-{number}", quantity);
        }
    }

    private static void UpdateRecords(ProduceRun run, bool cleared)
    {
        var p = run.Progress;
        var tx = run.Transaction;
        var score = p.ProduceScore;

        var produce = tx.All<UserProduce>().FirstOrDefault(r => r.ProduceId == p.ProduceId) ?? new UserProduce { ProduceId = p.ProduceId };
        produce.PlayCount++;
        produce.ClearCount += cleared ? 1 : 0;
        tx.Put(produce);

        var character = tx.All<UserProduceCharacter>().FirstOrDefault(r => r.CharacterId == p.CharacterId && r.ProduceId == p.ProduceId)
            ?? new UserProduceCharacter { CharacterId = p.CharacterId, ProduceId = p.ProduceId };
        character.PlayCount++;
        character.ClearCount += cleared ? 1 : 0;
        character.HighestScore = Math.Max(character.HighestScore, score);
        tx.Put(character);

        var idolCard = tx.All<UserProduceIdolCard>().FirstOrDefault(r => r.ProduceId == p.ProduceId && r.IdolCardId == p.IdolCardId)
            ?? new UserProduceIdolCard { ProduceId = p.ProduceId, IdolCardId = p.IdolCardId };
        idolCard.ClearCount++;
        if (RushRun.Is(run))
        {
            idolCard.EventHighestScore = Math.Max(idolCard.EventHighestScore, score);
        }
        else
        {
            idolCard.SeasonHighestScore = Math.Max(idolCard.SeasonHighestScore, score);
        }
        if (ProduceLives.Played(run.Master, p) is { } live && !tx.All<UserProduceLive>().Any(l => l.MusicId == live.MusicId && l.LiveType == live.Type))
        {
            tx.Put(new UserProduceLive { MusicId = live.MusicId, LiveType = live.Type });
        }
        idolCard.LiveType = Better(idolCard.LiveType, p.LiveType);
        tx.Put(idolCard);

        var group = tx.All<UserProduceGroupCharacter>().FirstOrDefault(r => r.CharacterId == p.CharacterId && r.ProduceGroupId == p.ProduceGroupId)
            ?? new UserProduceGroupCharacter { CharacterId = p.CharacterId, ProduceGroupId = p.ProduceGroupId };
        group.EndingLiveType = Better(group.EndingLiveType, p.LiveType);
        tx.Put(group);
    }

    private static UserMemory ToUserMemory(ProduceRun run, Common.Memory memory, ProduceResultRequest request)
    {
        var p = run.Progress;
        var live = ProduceLives.Played(run.Master, p);
        var row = new UserMemory
        {
            UserMemoryId = memory.UserMemoryId,
            MemoryTagId = request.MemoryTagId,
            IsProtected = request.IsMemoryProtected,
            AssetId = memory.AssetId,
            ImagePath = memory.ImagePath,
            Grade = memory.Grade,
            Power = memory.Power,
            ProduceId = p.ProduceId,
            CharacterId = memory.CharacterId,
            IdolCardId = memory.IdolCardId,
            IdolCardSkinId = memory.IdolCardSkinId,
            PlanType = memory.PlanType,
            IdolCardLevelLimitRank = memory.IdolCardLevelLimitRank,
            IdolCardPotentialRank = memory.IdolCardPotentialRank,
            ShotTime = run.Transaction.Now.ToUnixTimeMilliseconds(),
            ProduceCard = memory.ProduceCard?.Clone(),
            ProduceCardPhaseType = memory.ProduceCardPhaseType,
            Vocal = memory.Vocal,
            Dance = memory.Dance,
            Visual = memory.Visual,
            Stamina = memory.Stamina,
            EndingLiveType = p.LiveType,
            ProduceLiveType = live?.Type ?? ProduceLiveType.Unknown,
            MusicId = live?.MusicId ?? "",
            IsPrimaStella = memory.IsPrimaStella,
            LiveIdolCardSkinId = memory.IdolCardSkinId,
            IsHighScoreRush = RushRun.Is(run),
        };
        (row.LiveCostumeId, row.LiveCostumeHeadId) = ProduceLives.Costume(run.Transaction, run.Master, p, live);
        row.Abilities.AddRange(memory.Abilities.Select(a => new UserMemory.Types.MemoryAbility { Id = a.Id, Level = a.Level }));
        row.ExamBattleProduceCards.AddRange(memory.ExamBattleProduceCards.Select(c => c.Clone()));
        row.ExamBattleProduceItemIds.AddRange(memory.ExamBattleProduceItemIds);
        return row;
    }

    private static ProduceLiveType Better(ProduceLiveType current, ProduceLiveType candidate)
    {
        if (current == ProduceLiveType.Unknown)
        {
            return candidate;
        }
        return candidate != ProduceLiveType.Unknown && candidate < current ? candidate : current;
    }
}
