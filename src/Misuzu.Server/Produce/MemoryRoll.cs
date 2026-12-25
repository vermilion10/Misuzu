using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class MemoryRoll
{
    private const int ExamCardCount = 6;
    private const int ExamItemCount = 3;
    private const int AbilityCount = 5;

    public static int Score(ProduceRun run)
    {
        var p = run.Progress;
        var score = (p.Vocal + p.Dance + p.Visual) * 23 / 10;
        if (p.ProduceGroupId == "produce_group-002")
        {
            return score + (int)(1.703 * Math.Pow(Math.Max(0, p.VoteCount), 0.7269));
        }
        var final = p.Auditions.LastOrDefault(a => a.AuditionStepType == ProduceStepType.AuditionFinal)?.Score ?? 0;
        return score + ScoreTiers(final);
    }

    public static ResultGrade Grade(ProduceRun run, int score)
    {
        return run.Master.All<Master.ProduceGrade>()
            .Where(g => g.ProduceGroupId == run.Progress.ProduceGroupId && g.Threshold <= score)
            .OrderByDescending(g => g.Threshold)
            .Select(g => g.Grade)
            .FirstOrDefault(ResultGrade.F);
    }

    public static Common.Memory Roll(ProduceRun run, string userMemoryId, bool defaultImage)
    {
        var p = run.Progress;
        var plan = RewardPools.PlanType(run);
        var deck = run.ActiveDeck();
        var idolCards = deck.Where(c => c.OriginType == ProduceResourceOriginType.IdolCard).ToList();
        if (idolCards.Count == 0)
        {
            idolCards = run.Deck.Where(c => c.OriginType == ProduceResourceOriginType.IdolCard).ToList();
        }
        if (idolCards.Count == 0)
        {
            idolCards.Add(new UserProduceProgressProduceCard { ProduceCardId = run.Master.Get<Master.IdolCard>(p.IdolCardId).ProduceCardId, UpgradeCount = 1 });
        }
        var idolCard = idolCards[run.Random.Next(idolCards.Count)];
        var pool = deck.Where(c => c.OriginType is not (ProduceResourceOriginType.IdolCard or ProduceResourceOriginType.MemoryAbility) && Rarity(run, c) != ProduceCardRarity.N && !IsIdolCardOf(run, c)).ToList();

        var memory = new Common.Memory
        {
            UserMemoryId = userMemoryId,
            Grade = Grade(run, p.ProduceScore),
            CharacterId = p.CharacterId,
            IdolCardId = p.IdolCardId,
            IdolCardSkinId = p.IdolCardSkinId,
            PlanType = plan,
            IdolCardLevelLimitRank = p.IdolCardLevelLimitRank,
            IdolCardPotentialRank = p.IdolCardPotentialRank,
            Vocal = p.Vocal,
            Dance = p.Dance,
            Visual = p.Visual,
            Stamina = p.MaxStamina,
            IsPrimaStella = p.IsPrimaStella,
            IsHighScoreRush = RushRun.Is(run),
        };
        if (defaultImage && p.IsFailedProduce)
        {
            memory.AssetId = $"img_general_memory_all-produce-failure-{p.ProduceGroupId[^3..]}";
        }

        memory.ProduceCardPhaseType = run.Random.Next(2) == 0 ? ProduceMemoryProduceCardPhaseType.ProduceStart : ProduceMemoryProduceCardPhaseType.EndAuditionMid;
        if (pool.Count > 0)
        {
            var source = pool[run.Random.Next(pool.Count)];
            memory.ProduceCard = Card(source);
            if (memory.ProduceCardPhaseType == ProduceMemoryProduceCardPhaseType.ProduceStart)
            {
                memory.ProduceCard.UpgradeCount = 0;
                memory.ProduceCard.Customizes.Clear();
            }
        }

        memory.ExamBattleProduceCards.Add(Card(idolCard));
        memory.ExamBattleProduceCards.AddRange(pool.OrderBy(_ => run.Random.Next()).Take(ExamCardCount - memory.ExamBattleProduceCards.Count)
            .OrderBy(c => c.ProduceCardId, StringComparer.Ordinal).ThenBy(c => c.UpgradeCount).Select(Card));

        var items = p.ProduceItems.Select(i => i.ProduceItemId).Distinct().Where(id => CanInherit(run, id)).ToList();
        if (items.Count > 0)
        {
            memory.ExamBattleProduceItemIds.Add(items[0]);
            memory.ExamBattleProduceItemIds.AddRange(items.Skip(1).OrderBy(_ => run.Random.Next()).Take(ExamItemCount - 1).OrderBy(i => i, StringComparer.Ordinal));
        }

        memory.Abilities.AddRange(Abilities(run, plan, memory.Grade));
        memory.Power = Power(run, memory);
        return memory;
    }

    public static int Power(ProduceRun run, Common.Memory memory) => Power(run.Master, memory);

    public static int Power(MasterStore master, Common.Memory memory)
    {
        var setting = master.All<Master.Setting>().First();
        var resources = memory.ExamBattleProduceCards.Sum(c => CardEvaluation(master, c))
            + memory.ExamBattleProduceItemIds.Sum(id => master.Find<Master.ProduceItem>(id)?.Evaluation ?? 0);
        return (int)(((long)(memory.Vocal + memory.Dance + memory.Visual) * setting.MemoryPowerParameterCoefficientPermil
            + (long)memory.Stamina * setting.MemoryPowerStaminaCoefficientPermil
            + (long)resources * setting.MemoryPowerProduceResourceEvaluationCoefficientPermil) / 1000);
    }

    private static int CardEvaluation(MasterStore master, Common.ProduceCard card)
    {
        var definition = master.All<Master.ProduceCard>().FirstOrDefault(c => c.Id == card.Id && c.UpgradeCount == card.UpgradeCount);
        if (definition is null)
        {
            return 0;
        }
        var perCustomize = master.All<Master.ProduceCardCustomizeRarityEvaluation>().FirstOrDefault(e => e.Rarity == definition.Rarity)?.Evaluation ?? 0;
        return definition.Evaluation + card.Customizes.Sum(c => c.CustomizeCount) * perCustomize;
    }

    private static IEnumerable<Common.MemoryAbility> Abilities(ProduceRun run, ProducePlanType plan, ResultGrade grade)
    {
        var group = run.Progress.ProduceGroupId;
        var planToken = plan == ProducePlanType.Common ? "common" : plan.ToString().ToLowerInvariant();
        var candidates = run.Master.All<Master.MemoryAbility>()
            .Where(a => a.Id.StartsWith("memory_ability-", StringComparison.Ordinal) && !a.IsUniqueActivation && a.Level == 1)
            .Where(a => a.ProduceGroupIds.Count == 0 || a.ProduceGroupIds.Contains(group))
            .Where(a => a.SkillId.StartsWith("p_memory_skill-common-", StringComparison.Ordinal) || a.SkillId.StartsWith($"p_memory_skill-{planToken}-", StringComparison.Ordinal))
            .GroupBy(a => BaseSkill(a.SkillId))
            .ToList();
        var high = grade >= ResultGrade.Ss ? 30 : grade >= ResultGrade.S ? 20 : 10;
        foreach (var skill in candidates.OrderBy(_ => run.Random.Next()).Take(AbilityCount))
        {
            var roll = run.Random.Next(100);
            var tier = roll < high ? "03" : roll < high + (100 - high) / 2 ? "02" : "01";
            var pick = skill.FirstOrDefault(a => Tier(a.SkillId) == tier) ?? skill.OrderBy(a => a.SkillId, StringComparer.Ordinal).First();
            yield return new Common.MemoryAbility { Id = pick.Id, Level = pick.Level };
        }
    }

    private static string BaseSkill(string skillId)
    {
        var parts = skillId.Split('-');
        return parts.Length > 2 ? string.Join('-', parts[..^2]) : skillId;
    }

    private static string Tier(string skillId)
    {
        var parts = skillId.Split('-');
        return parts.Length > 2 ? parts[^2] : "";
    }

    private static bool IsIdolCardOf(ProduceRun run, UserProduceProgressProduceCard card)
    {
        return run.Master.Find<Master.ProduceCard>(card.ProduceCardId, card.UpgradeCount) is { } master && (master.OriginIdolCardId.Length > 0 || master.OriginPrimaStellaIdolCardId.Length > 0);
    }

    private static bool CanInherit(ProduceRun run, string itemId)
    {
        return run.Master.Find<Master.ProduceItem>(itemId) is not { } item
            || (item.IsExamEffect && !item.IsHighScoreRush && !item.IsChallenge && (item.OriginIdolCardId.Length == 0 || item.OriginIdolCardId == run.Progress.IdolCardId));
    }

    private static ProduceCardRarity Rarity(ProduceRun run, UserProduceProgressProduceCard card)
    {
        return run.Master.All<Master.ProduceCard>().FirstOrDefault(c => c.Id == card.ProduceCardId)?.Rarity ?? ProduceCardRarity.N;
    }

    internal static Common.ProduceCard Card(UserProduceProgressProduceCard card)
    {
        var result = new Common.ProduceCard { Id = card.ProduceCardId, UpgradeCount = card.UpgradeCount, ProduceCardSkinId = card.ProduceCardSkinId };
        result.Customizes.AddRange(card.Customizes.Select(c => c.Clone()));
        return result;
    }

    private static int ScoreTiers(int score)
    {
        var tiers = new (int Upper, int Permil)[] { (5000, 300), (10000, 150), (20000, 80), (30000, 40), (40000, 20), (int.MaxValue, 10) };
        long total = 0;
        var lower = 0;
        foreach (var (upper, permil) in tiers)
        {
            if (score <= lower)
            {
                break;
            }
            total += (long)(Math.Min(score, upper) - lower) * permil;
            lower = upper;
        }
        return (int)(total / 1000);
    }
}
