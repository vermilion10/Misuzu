using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class CustomizeItems
{
    private const int OfferCount = 3;

    public static List<UserProduceProgressEffect.Types.Reward> Bases(ProduceRun run)
    {
        var plan = RewardPools.PlanType(run);
        return run.Master.All<Master.ProduceCustomizeItem>()
            .Where(i => i.IsBase && i.PlanType == plan)
            .OrderBy(i => i.Id, StringComparer.Ordinal)
            .Take(OfferCount)
            .Select(Reward)
            .ToList();
    }

    public static List<UserProduceProgressEffect.Types.Reward> Upgrades(ProduceRun run)
    {
        var current = run.Transaction.All<UserProduceProgressProduceCustomizeItem>().FirstOrDefault();
        if (current is null)
        {
            return [];
        }
        var children = run.Master.All<Master.ProduceCustomizeItemRelationship>()
            .Where(r => r.ParentProduceCustomizeItemId == current.ProduceCustomizeItemId)
            .Select(r => r.ChildProduceCustomizeItemId)
            .ToList();
        return children.OrderBy(_ => run.Random.Next()).Take(OfferCount)
            .Select(id => run.Master.Find<Master.ProduceCustomizeItem>(id))
            .Where(i => i is not null)
            .Select(i => Reward(i!))
            .ToList();
    }

    public static void Set(ProduceRun run, string id)
    {
        var p = run.Progress;
        foreach (var old in run.Transaction.All<UserProduceProgressProduceCustomizeItem>().ToList())
        {
            var stale = p.ExamStatusEnchants.Where(e => e.OriginType == ProduceTriggerOriginType.ProduceCustomizeItem && e.OriginOwnerId == old.ProduceCustomizeItemId).ToList();
            foreach (var enchant in stale)
            {
                p.ExamStatusEnchants.Remove(enchant);
            }
            run.Transaction.Delete(old);
        }
        run.Transaction.Put(new UserProduceProgressProduceCustomizeItem { Number = 1, ProduceCustomizeItemId = id });
    }

    public static void Fire(ProduceRun run, TriggerContext context, ILogger? logger)
    {
        foreach (var item in run.Transaction.All<UserProduceProgressProduceCustomizeItem>().ToList())
        {
            var master = run.Master.Find<Master.ProduceCustomizeItem>(item.ProduceCustomizeItemId);
            if (master is null || master.ProduceTriggerId.Length == 0 || (master.ProduceEffectTriggerCount > 0 && item.TriggerCount >= master.ProduceEffectTriggerCount))
            {
                continue;
            }
            var trigger = run.Master.Find<Master.ProduceTrigger>(master.ProduceTriggerId);
            if (trigger is null || trigger.PhaseType != context.Phase || !SkillEngine.Matches(run, TriggerCondition.Parse(master.ProduceTriggerId), context))
            {
                continue;
            }
            var origin = new ProduceTriggerOrigin { OriginType = ProduceTriggerOriginType.ProduceCustomizeItem, OriginOwnerId = item.ProduceCustomizeItemId };
            var fired = false;
            foreach (var effectId in master.ProduceEffectIds)
            {
                if (run.Master.Find<Master.ProduceEffect>(effectId) is not { } effect)
                {
                    continue;
                }
                if (effect.ProduceEffectType == ProduceEffectType.ExamStatusEnchant)
                {
                    var result = run.AddEffectResult(effect, origin, 0);
                    result.EffectTargetId = effect.ProduceExamStatusEnchantId;
                    run.Progress.ExamStatusEnchants.Add(new UserProduceProgress.Types.ExamStatusEnchant { OriginType = origin.OriginType, OriginOwnerId = origin.OriginOwnerId, Id = effect.ProduceExamStatusEnchantId });
                    fired = true;
                    continue;
                }
                if (Effects.Apply(run, effect, origin, null, logger, master.ProduceTriggerId))
                {
                    fired = true;
                }
            }
            if (fired)
            {
                item.TriggerCount++;
                item.ReactionCount++;
                run.Transaction.Put(item);
            }
        }
    }

    public static void CountQueued(ProduceRun run, UserProduceProgressEffect row)
    {
        if (run.Master.Find<Master.ProduceCustomizeItem>(row.OriginOwnerId)?.ProduceEffectIds.FirstOrDefault() != row.ProduceEffectId)
        {
            return;
        }
        if (run.Transaction.All<UserProduceProgressProduceCustomizeItem>().FirstOrDefault(i => i.ProduceCustomizeItemId == row.OriginOwnerId) is { } item)
        {
            item.TriggerCount++;
            item.ReactionCount++;
            run.Transaction.Put(item);
        }
    }

    private static UserProduceProgressEffect.Types.Reward Reward(Master.ProduceCustomizeItem item) => new()
    {
        ResourceType = ProduceResourceType.ProduceCustomizeItem,
        ResourceId = item.Id,
        Quantity = 1,
    };
}
