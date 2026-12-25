using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Api.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Handlers;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class SelectionMemories
{
    private const string Table = "SelectionMemory";
    private const string EventTable = "SelectionMemoryEvents";
    private const string SeedTable = "SelectionMemorySeed";

    public static bool IsSelection(ProduceRun run) => run.Master.Find<Master.Produce>(run.Progress.ProduceId)?.ProduceSplitType == ProduceSplitType.Selection;

    public static IReadOnlyList<Common.SelectionMemory> All(UserTransaction tx, ReplayStore replay)
    {
        Seed(tx, replay);
        return tx.AllLocal<Common.SelectionMemory>(Table).OrderByDescending(m => m.ClearedTime).ToList();
    }

    public static Common.SelectionMemory Get(UserTransaction tx, ReplayStore replay, string id)
    {
        Seed(tx, replay);
        return tx.FindLocal<Common.SelectionMemory>(Table, id) ?? throw GameErrorException.NotFound($"selection memory {id}");
    }

    public static IReadOnlyList<UserProduceProgressEvent> Events(UserTransaction tx, Common.SelectionMemory memory)
    {
        var stored = tx.FindLocal<UserData>(EventTable, memory.UserSelectionMemoryId);
        if (stored is not null)
        {
            return stored.UserProduceProgressEventList;
        }
        return memory.SupportCards.SelectMany(s => s.EventDetailIds)
            .Select((id, i) => new UserProduceProgressEvent { ProduceStepEventDetailId = id, Number = i + 1, Success = true })
            .ToList();
    }

    public static SelectionMemoryListResponse List(UserTransaction tx, ReplayStore replay)
    {
        var response = new SelectionMemoryListResponse();
        foreach (var memory in All(tx, replay))
        {
            response.SelectionMemories.Add(MessageCopy.ByName(memory, new SelectionMemoryListResponse.Types.SelectionMemory()));
        }
        return response;
    }

    public static void UpdateProtection(UserTransaction tx, ReplayStore replay, string id, bool isProtected)
    {
        var memory = Get(tx, replay, id);
        memory.IsProtected = isProtected;
        tx.PutLocal(Table, memory, id);
    }

    public static void UpdateTag(UserTransaction tx, ReplayStore replay, string id, string tag)
    {
        var memory = Get(tx, replay, id);
        memory.MemoryTagId = tag;
        tx.PutLocal(Table, memory, id);
    }

    public static void Exchange(UserTransaction tx, ReplayStore replay, IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            var memory = Get(tx, replay, id);
            if (memory.IsProtected)
            {
                throw GameErrorException.Invalid($"selection memory {id} is protected");
            }
            tx.DeleteLocal(Table, id);
            tx.DeleteLocal(EventTable, id);
        }
    }

    public static void MarkUsed(UserTransaction tx, Common.SelectionMemory memory)
    {
        memory.LastUsedTime = tx.Now.ToUnixTimeMilliseconds();
        tx.PutLocal(Table, memory, memory.UserSelectionMemoryId);
    }

    public static Common.SelectionMemory Create(ProduceRun run, string id)
    {
        var p = run.Progress;
        var tx = run.Transaction;
        var memory = new Common.SelectionMemory
        {
            UserSelectionMemoryId = id,
            Grade = MemoryRoll.Grade(run, p.ProduceScore),
            ImagePath = "",
            ProduceId = p.ProduceId,
            CharacterId = p.CharacterId,
            IdolCardId = p.IdolCardId,
            IdolCardSkinId = p.IdolCardSkinId,
            PlanType = RewardPools.PlanType(run),
            IdolCardLevelLimitRank = p.IdolCardLevelLimitRank,
            IdolCardPotentialRank = p.IdolCardPotentialRank,
            StartDearnessLevel = p.StartDearnessLevel,
            IsPrimaStella = p.IsPrimaStella,
            IsEasyMode = EasyMode.Is(run),
            Vocal = p.Vocal,
            Dance = p.Dance,
            Visual = p.Visual,
            VocalGrowthRatePermil = p.VocalGrowthRatePermil,
            DanceGrowthRatePermil = p.DanceGrowthRatePermil,
            VisualGrowthRatePermil = p.VisualGrowthRatePermil,
            Stamina = p.MaxStamina,
            Star = p.Star,
            LessonVocalSpChangeRatePermil = p.LessonVocalSpChangeRatePermil,
            LessonDanceSpChangeRatePermil = p.LessonDanceSpChangeRatePermil,
            LessonVisualSpChangeRatePermil = p.LessonVisualSpChangeRatePermil,
            StaminaRecoverValueRatePermil = p.StaminaRecoverValueRatePermil,
            StaminaReduceValueRatePermil = p.StaminaReduceValueRatePermil,
            ProducePointAdditionValueRatePermil = p.ProducePointAdditionValueRatePermil,
            HiddenProduceCardReroll = p.HiddenProduceCardReroll,
            HiddenProduceCardExclude = p.HiddenProduceCardExclude,
            HiddenShopReroll = p.HiddenShopReroll,
            ProduceCardRemainSelectRerollCount = p.ProduceCardRemainSelectRerollCount,
            ProduceCardRemainExcludeCount = p.ProduceCardRemainExcludeCount,
            ShopRemainRerollCount = p.ShopRemainRerollCount,
            VocalAdditionalLimit = p.VocalAdditionalLimit,
            DanceAdditionalLimit = p.DanceAdditionalLimit,
            VisualAdditionalLimit = p.VisualAdditionalLimit,
            ClearedTime = tx.Now.ToUnixTimeMilliseconds(),
            ProduceHighScoreId = p.ProduceHighScoreId,
        };
        memory.ExcludeProduceCardIds.AddRange(p.ExcludeProduceCardIds);
        foreach (var panel in tx.All<UserProduceGrowthPanel>().Where(g => g.Enable).OrderBy(g => g.ProduceGrowthPanelId, StringComparer.Ordinal))
        {
            memory.ActivateProduceGrowthPanelIds.Add(panel.ProduceGrowthPanelId);
            memory.ActivateProduceGrowthPanelLevels.Add(panel.Level);
        }
        foreach (var card in run.ActiveDeck())
        {
            var common = new Common.ProduceCard { Id = card.ProduceCardId, UpgradeCount = card.UpgradeCount, ProduceCardSkinId = card.ProduceCardSkinId };
            common.Customizes.AddRange(card.Customizes);
            memory.ProduceCards.Add(new Common.SelectionProduceCard { ProduceCard = common, FromMemory = card.OriginType == ProduceResourceOriginType.MemoryAbility });
        }
        memory.ProduceItems.AddRange(p.ProduceItems.Select(i => new Common.SelectionProduceItem { Id = i.ProduceItemId, TriggerCount = i.FireCount, ReactionCount = i.ReactionCount }));
        memory.ProduceCustomizeItems.AddRange(tx.All<UserProduceProgressProduceCustomizeItem>().OrderBy(i => i.Number)
            .Select(i => new Common.SelectionProduceCustomizeItem { ProduceCustomizeItemId = i.ProduceCustomizeItemId, TriggerCount = i.TriggerCount, ReactionCount = i.ReactionCount }));
        var events = tx.All<UserProduceProgressEvent>().OrderBy(e => e.Number).ToList();
        foreach (var support in run.SupportCards)
        {
            var row = new Common.SelectionSupportCard { Number = support.Number, SupportCardId = support.SupportCardId, Level = support.Level, LevelLimitRank = support.LevelLimitRank, IsRental = support.IsRental };
            row.ProduceSkills.AddRange(support.ProduceSkills.Select(s => new Common.SelectionProduceSkill { Id = s.Id, Level = s.Level, TriggerCount = s.TriggerCount }));
            var prefix = $"event-detail-{support.SupportCardId}-";
            row.EventDetailIds.AddRange(events.Select(e => e.ProduceStepEventDetailId).Where(e => e.StartsWith(prefix, StringComparison.Ordinal)));
            memory.SupportCards.Add(row);
        }
        foreach (var slot in run.Memories)
        {
            var row = new Common.SelectionMemorySlot { Number = slot.Number, UserMemoryId = slot.UserMemoryId, IsRental = slot.IsRental, Memory = slot.Memory };
            row.MemoryAbilities.AddRange(slot.Abilities.Select(a => new Common.SelectionMemoryAbility { Id = a.Id, Level = a.Level, TriggerCount = a.TriggerCount }));
            memory.Memories.Add(row);
        }
        foreach (var schedule in tx.All<UserProduceProgressSchedule>().OrderBy(s => s.StepNumber))
        {
            var row = new Common.ProduceSchedule { Number = schedule.StepNumber, SelectedStepType = schedule.SelectedStepType };
            row.StepTypes.AddRange(schedule.StepTypes);
            row.StepSubParameterTypes.AddRange(schedule.StepSubParameterTypes);
            memory.Schedules.Add(row);
        }
        tx.PutLocal(Table, memory, id);
        var stored = new UserData();
        stored.UserProduceProgressEventList.AddRange(events);
        tx.PutLocal(EventTable, stored, id);
        return memory;
    }

    private static void Seed(UserTransaction tx, ReplayStore replay)
    {
        if (tx.FindLocal<Common.SelectionMemory>(SeedTable, "done") is not null)
        {
            return;
        }
        tx.PutLocal(SeedTable, new Common.SelectionMemory { UserSelectionMemoryId = "done" }, "done");
        var full = replay.All("/client.api.SelectionMemory/Get").OfType<SelectionMemoryGetResponse>()
            .Select(r => r.SelectionMemory).Where(m => m is not null)
            .GroupBy(m => m.UserSelectionMemoryId).ToDictionary(g => g.Key, g => g.Last());
        var listed = replay.All("/client.api.SelectionMemory/List").OfType<SelectionMemoryListResponse>().LastOrDefault();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var summary in listed?.SelectionMemories ?? [])
        {
            var memory = full.TryGetValue(summary.UserSelectionMemoryId, out var detail) ? detail.Clone() : MessageCopy.ByName(summary, new Common.SelectionMemory());
            tx.PutLocal(Table, memory, memory.UserSelectionMemoryId);
            ids.Add(memory.UserSelectionMemoryId);
        }
        foreach (var (id, memory) in full)
        {
            if (listed is null && ids.Add(id))
            {
                tx.PutLocal(Table, memory.Clone(), id);
            }
        }
    }
}
