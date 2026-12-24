using Misuzu.Server.Handlers;
using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;

namespace Misuzu.Server.Produce;

public static class ProduceHistories
{
    private const string Table = "ProduceHistory";

    public static void Save(ProduceRun run, Common.Memory memory)
    {
        run.Transaction.PutLocal(Table, Build(run, memory), memory.UserMemoryId);
    }

    private static Common.ProduceHistory? Pending(UserTransaction tx, MasterStore master, string userMemoryId)
    {
        if (tx.All<UserProduceProgress>().FirstOrDefault() is not { Status: ProduceProgressStatus.Result, ResultMemory: { } memory } || memory.UserMemoryId != userMemoryId)
        {
            return null;
        }
        var latest = tx.All<UserProduceRerollMemory>().MaxBy(r => r.Number)?.ResultMemory ?? memory;
        return Build(new ProduceRun(tx, master, Random.Shared), latest);
    }

    private static Common.ProduceHistory Build(ProduceRun run, Common.Memory memory)
    {
        var p = run.Progress;
        var tx = run.Transaction;
        var history = new Common.ProduceHistory
        {
            ProduceId = p.ProduceId,
            Score = p.ProduceScore,
            Grade = memory.Grade,
            ProducerLevel = p.ProducerLevel,
            ClearedTime = tx.Now.ToUnixTimeMilliseconds(),
            IdolCardId = p.IdolCardId,
            IdolCardSkinId = p.IdolCardSkinId,
            LevelLimitRank = p.IdolCardLevelLimitRank,
            PotentialRank = p.IdolCardPotentialRank,
            IsPrimaStella = p.IsPrimaStella,
            Memory = memory.Clone(),
            Vocal = p.Vocal,
            Dance = p.Dance,
            Visual = p.Visual,
            VocalGrowthRatePermil = p.VocalGrowthRatePermil,
            DanceGrowthRatePermil = p.DanceGrowthRatePermil,
            VisualGrowthRatePermil = p.VisualGrowthRatePermil,
            MaxStamina = p.MaxStamina,
            VoteCount = p.VoteCount,
            Star = p.Star,
            HighScoreGold = p.HighScoreGold,
            IsHighScoreRush = RushRun.Is(run),
            ProduceHighScoreId = p.ProduceHighScoreId,
        };
        history.TrueEndProduceTypes.AddRange(p.TrueEndProduceTypes);
        history.Auditions.AddRange(p.Auditions.Select(a => new Common.ProduceHistory.Types.Audition { StepType = a.AuditionStepType, StepSelectNumber = a.SelectNumber, Rank = a.Rank, Score = a.Score }));
        history.DeckSupportCards.AddRange(run.SupportCards.Select(s => new Common.ProduceHistory.Types.DeckSupportCard { Id = s.SupportCardId, Level = s.Level, LevelLimitRank = s.LevelLimitRank, IsRental = s.IsRental }));
        history.DeckMemories.AddRange(run.Memories.Where(m => m.Memory is not null).Select(m => new Common.ProduceHistory.Types.DeckMemory { Memory = m.Memory.Clone(), IsRental = m.IsRental }));
        history.ProduceCards.AddRange(run.Deck.Where(c => !c.Deleted).Select(c => new Common.ProduceHistory.Types.DeckProduceCard { ProduceCard = MemoryRoll.Card(c), FromMemory = c.OriginType == ProduceResourceOriginType.MemoryAbility }));
        history.ProduceItemIds.AddRange(p.ProduceItems.Select(i => i.ProduceItemId));
        history.Schedules.AddRange(tx.All<UserProduceProgressSchedule>().OrderBy(s => s.StepNumber).Select(s =>
        {
            var schedule = new Common.ProduceSchedule { Number = s.StepNumber, SelectedStepType = s.SelectedStepType, RefreshStamina = s.RefreshStamina };
            schedule.StepTypes.AddRange(s.StepTypes);
            schedule.StepSubParameterTypes.AddRange(s.StepSubParameterTypes);
            return schedule;
        }));
        return history;
    }

    public static void MarkMissing(UserTransaction tx, ReplayStore replay)
    {
        var recorded = replay.Every("/client.api.Produce/History").OfType<ProduceHistoryResponse>()
            .Select(r => r.ProduceHistory?.Memory?.UserMemoryId ?? "")
            .ToHashSet(StringComparer.Ordinal);
        foreach (var memory in tx.All<UserMemory>().Where(m => !m.NoProduceHistory).ToList())
        {
            if (!recorded.Contains(memory.UserMemoryId) && tx.FindLocal<Common.ProduceHistory>(Table, memory.UserMemoryId) is null)
            {
                memory.NoProduceHistory = true;
                tx.Put(memory);
            }
        }
    }

    public static ProduceHistoryResponse Get(UserTransaction tx, MasterStore master, ReplayStore replay, ProduceHistoryRequest request)
    {
        if (tx.FindLocal<Common.ProduceHistory>(Table, request.UserMemoryId) is { } stored)
        {
            return new ProduceHistoryResponse { ProduceHistory = stored };
        }
        if (replay.FindExact("/client.api.Produce/History", request) is ProduceHistoryResponse recorded)
        {
            return new ProduceHistoryResponse { ProduceHistory = recorded.ProduceHistory, Profile = recorded.Profile };
        }
        if (Pending(tx, master, request.UserMemoryId) is { } pending)
        {
            return new ProduceHistoryResponse { ProduceHistory = pending };
        }
        var memory = tx.Find<UserMemory>(request.UserMemoryId) ?? throw GameErrorException.NotFound($"memory {request.UserMemoryId}");
        var history = new Common.ProduceHistory
        {
            ProduceId = memory.ProduceId,
            Grade = memory.Grade,
            ProducerLevel = Progression.Level(master, tx.Single<UserProfile>().Exp),
            ClearedTime = memory.ShotTime,
            IdolCardId = memory.IdolCardId,
            IdolCardSkinId = memory.IdolCardSkinId,
            LevelLimitRank = memory.IdolCardLevelLimitRank,
            PotentialRank = memory.IdolCardPotentialRank,
            IsPrimaStella = memory.IsPrimaStella,
            Vocal = memory.Vocal,
            Dance = memory.Dance,
            Visual = memory.Visual,
            MaxStamina = memory.Stamina,
            Memory = MessageCopy.ByName(memory, new Common.Memory()),
        };
        history.ProduceCards.AddRange(memory.ExamBattleProduceCards.Select(c => new Common.ProduceHistory.Types.DeckProduceCard { ProduceCard = c.Clone() }));
        history.ProduceItemIds.AddRange(memory.ExamBattleProduceItemIds);
        return new ProduceHistoryResponse { ProduceHistory = history };
    }
}
