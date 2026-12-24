using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public sealed record TriggerContext(ProducePhaseType Phase, ProduceParameterType LessonParameter = ProduceParameterType.Unknown, string LessonKind = "", Master.ProduceCard? Card = null);

public static class SkillEngine
{
    private static readonly Dictionary<string, string> ModeProduceIds = new(StringComparer.Ordinal)
    {
        ["nia_master"] = "produce-005",
        ["hajime_legend"] = "produce-006",
        ["hajime_legend_ssr"] = "produce-006",
    };

    public static void Fire(ProduceRun run, TriggerContext context, ILogger? logger = null)
    {
        foreach (var skill in Skills(run))
        {
            var master = run.Master.Find<Master.ProduceSkill>(skill.Id, skill.Level);
            if (master is null)
            {
                logger?.LogWarning("Produce skill {Skill} level {Level} is not in the master data", skill.Id, skill.Level);
                continue;
            }
            if (master.ActivationCount > 0 && skill.TriggerCount >= master.ActivationCount)
            {
                continue;
            }
            var fired = false;
            foreach (var (triggerId, effectId, ratePermil) in Slots(master))
            {
                var trigger = run.Master.Find<Master.ProduceTrigger>(triggerId);
                if (trigger is null || trigger.PhaseType != context.Phase || !Matches(run, TriggerCondition.Parse(triggerId), context))
                {
                    continue;
                }
                if (context.Card is not null && CardSearch.FromTriggerId(triggerId) is { } search && !CardSearch.Matches(run, search, context.Card))
                {
                    continue;
                }
                if (ratePermil > 0 && !run.Chance(ratePermil))
                {
                    continue;
                }
                var effect = run.Master.Find<Master.ProduceEffect>(effectId);
                if (effect is null)
                {
                    logger?.LogWarning("Produce effect {Effect} is not in the master data", effectId);
                    continue;
                }
                if (Effects.Apply(run, effect, skill.Origin(master.Level), skill.Owner, logger, triggerId))
                {
                    fired = true;
                }
            }
            if (fired)
            {
                Count(run, skill);
            }
        }
        FireItems(run, context, logger);
        CustomizeItems.Fire(run, context, logger);
    }

    private static void FireItems(ProduceRun run, TriggerContext context, ILogger? logger)
    {
        foreach (var item in run.Progress.ProduceItems.ToList())
        {
            var master = run.Master.Find<Master.ProduceItem>(item.ProduceItemId);
            if (master is null || master.IsExamEffect)
            {
                continue;
            }
            var limited = master.FireLimit > 0 && item.FireCount + QueuedFires(run, master) >= master.FireLimit;
            if (limited && master.FireInterval <= 1)
            {
                continue;
            }
            var fired = false;
            var reacted = false;
            var slots = master.Skills.Count > 0
                ? master.Skills.Select(s => (Trigger: s.ProduceTriggerId.Length > 0 ? s.ProduceTriggerId : master.ProduceTriggerId, EffectId: s.ProduceItemEffectId))
                : master.ProduceItemEffectIds.Select(id => (Trigger: master.ProduceTriggerId, EffectId: id));
            foreach (var (triggerId, itemEffectId) in slots)
            {
                if (triggerId.Length == 0)
                {
                    continue;
                }
                var trigger = run.Master.Find<Master.ProduceTrigger>(triggerId);
                if (trigger is null || trigger.PhaseType != context.Phase || !Matches(run, TriggerCondition.Parse(triggerId), context))
                {
                    continue;
                }
                if (context.Card is not null && CardSearch.FromTriggerId(triggerId) is { } search && !CardSearch.Matches(run, search, context.Card))
                {
                    continue;
                }
                if (master.FireInterval > 1)
                {
                    if (!reacted)
                    {
                        reacted = true;
                        item.ReactionCount++;
                    }
                    if (limited || item.ReactionCount % master.FireInterval != 0)
                    {
                        break;
                    }
                }
                var itemEffect = run.Master.All<Master.ProduceItemEffect>().FirstOrDefault(e => e.Id == itemEffectId);
                var effect = itemEffect is null || itemEffect.ProduceEffectId.Length == 0 ? null : run.Master.Find<Master.ProduceEffect>(itemEffect.ProduceEffectId);
                if (effect is null)
                {
                    continue;
                }
                var origin = new ProduceTriggerOrigin { OriginType = ProduceTriggerOriginType.Item, OriginOwnerId = item.ProduceItemId, OriginId = itemEffectId };
                if (Effects.Apply(run, effect, origin, null, logger, triggerId))
                {
                    fired = true;
                }
            }
            if (fired)
            {
                item.FireCount++;
                if (!reacted)
                {
                    item.ReactionCount++;
                }
            }
        }
    }

    public static void CountQueuedItem(ProduceRun run, UserProduceProgressEffect row)
    {
        var master = run.Master.Find<Master.ProduceItem>(row.OriginOwnerId);
        var item = run.Progress.ProduceItems.LastOrDefault(i => i.ProduceItemId == row.OriginOwnerId);
        if (master is null || item is null || row.OriginId != FirstEffect(master))
        {
            return;
        }
        item.FireCount++;
        if (master.FireInterval <= 1)
        {
            item.ReactionCount++;
        }
    }

    private static int QueuedFires(ProduceRun run, Master.ProduceItem master)
    {
        return run.Transaction.All<UserProduceProgressEffect>().Count(e => e.OriginType == ProduceTriggerOriginType.Item && e.OriginOwnerId == master.Id && e.OriginId == FirstEffect(master) && e.PickRangeType != ProducePickRangeType.Select);
    }

    private static string FirstEffect(Master.ProduceItem master)
    {
        return master.Skills.Count > 0 ? master.Skills[0].ProduceItemEffectId : master.ProduceItemEffectIds.FirstOrDefault("");
    }

    public static bool Matches(ProduceRun run, TriggerCondition condition, TriggerContext context)
    {
        if (condition.Mode is { } mode && (!ModeProduceIds.TryGetValue(mode, out var produceId) || produceId != run.Progress.ProduceId))
        {
            return false;
        }
        if (condition.Lesson is { } lesson && !MatchesLesson(lesson, context))
        {
            return false;
        }
        if (condition.Stat is { } stat)
        {
            long value = stat switch
            {
                "vocal" => run.Progress.Vocal,
                "dance" => run.Progress.Dance,
                "visual" => run.Progress.Visual,
                "produce_point" => run.Progress.ProducePoint,
                "produce_card_count" => run.Deck.Count,
                "stamina_ratio" => run.Progress.MaxStamina == 0 ? 0 : run.Progress.Stamina * 1000L / run.Progress.MaxStamina,
                _ => -1,
            };
            if (value < 0 || !condition.InRange(value))
            {
                return false;
            }
        }
        return true;
    }

    private static bool MatchesLesson(string lesson, TriggerContext context)
    {
        if (context.LessonParameter == ProduceParameterType.Unknown)
        {
            return false;
        }
        var parts = lesson.Split('_');
        foreach (var part in parts.Skip(1))
        {
            var ok = part switch
            {
                "vocal" => context.LessonParameter == ProduceParameterType.Vocal,
                "dance" => context.LessonParameter == ProduceParameterType.Dance,
                "visual" => context.LessonParameter == ProduceParameterType.Visual,
                "sp" or "normal" or "hard" => context.LessonKind == part,
                _ => false,
            };
            if (!ok)
            {
                return false;
            }
        }
        return true;
    }

    public static void CountQueued(ProduceRun run, ProduceTriggerOriginType originType, string ownerId, string skillId)
    {
        var skill = Skills(run).FirstOrDefault(s => s.OriginType == originType && s.OwnerId == ownerId && s.Id == skillId);
        if (skill is not null)
        {
            Count(run, skill);
        }
    }

    private static void Count(ProduceRun run, SkillHandle skill)
    {
        skill.Increment();
        switch (skill.Owner)
        {
            case UserProduceProgressSupportCard card:
                run.Transaction.Put(card);
                break;
            case UserProduceProgressMemory memory:
                run.Transaction.Put(memory);
                break;
        }
    }

    private static IEnumerable<(string Trigger, string Effect, int Rate)> Slots(Master.ProduceSkill skill)
    {
        if (skill.ProduceTriggerId1.Length > 0) yield return (skill.ProduceTriggerId1, skill.ProduceEffectId1, skill.ActivationRatePermil1);
        if (skill.ProduceTriggerId2.Length > 0) yield return (skill.ProduceTriggerId2, skill.ProduceEffectId2, skill.ActivationRatePermil2);
        if (skill.ProduceTriggerId3.Length > 0) yield return (skill.ProduceTriggerId3, skill.ProduceEffectId3, skill.ActivationRatePermil3);
    }

    private static IEnumerable<SkillHandle> Skills(ProduceRun run)
    {
        var progress = run.Progress;
        foreach (var skill in progress.CharacterProduceSkills)
        {
            yield return new SkillHandle(skill.Id, skill.Level, skill.TriggerCount, ProduceTriggerOriginType.Character, progress.CharacterId, null, () => skill.TriggerCount++);
        }
        foreach (var skill in progress.IdolCardProduceSkills)
        {
            yield return new SkillHandle(skill.Id, skill.Level, skill.TriggerCount, ProduceTriggerOriginType.IdolCard, progress.IdolCardId, null, () => skill.TriggerCount++);
        }
        foreach (var card in run.SupportCards)
        {
            for (var i = 0; i < card.ProduceSkills.Count; i++)
            {
                var skill = card.ProduceSkills[i];
                var index = i;
                yield return new SkillHandle(skill.Id, skill.Level, skill.TriggerCount, ProduceTriggerOriginType.SupportCard, card.SupportCardId, card, () =>
                {
                    skill.TriggerCount++;
                    if (index < card.ProduceSkillTriggerCounts.Count)
                    {
                        card.ProduceSkillTriggerCounts[index] = skill.TriggerCount;
                    }
                });
            }
        }
        foreach (var memory in run.Memories)
        {
            foreach (var ability in memory.Abilities)
            {
                var master = run.Master.Find<Master.MemoryAbility>(ability.Id, ability.Level);
                if (master is null || master.SkillId.Length == 0)
                {
                    continue;
                }
                yield return new SkillHandle(master.SkillId, 1, ability.TriggerCount, ProduceTriggerOriginType.Memory, memory.UserMemoryId, memory, () => ability.TriggerCount++);
            }
        }
    }

    public sealed record SkillHandle(string Id, int Level, int TriggerCount, ProduceTriggerOriginType OriginType, string OwnerId, object? Owner, Action Increment)
    {
        public ProduceTriggerOrigin Origin(int level) => new()
        {
            OriginType = OriginType,
            OriginOwnerId = OwnerId,
            OriginId = Id,
            OriginLevel = level,
        };
    }
}
