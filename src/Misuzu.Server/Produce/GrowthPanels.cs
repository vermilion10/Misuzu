using Campus.Common.Proto.Client.Common;
using Common = Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class GrowthPanels
{
    public static void Apply(ProduceRun run, Master.Produce produce, Master.ProduceGroup group, ILogger? logger)
    {
        var sheets = run.Master.All<Master.ProduceGrowthPanelSheet>().Where(s => s.ProduceType == group.Type).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        if (sheets.Count == 0)
        {
            return;
        }
        var final = produce.ProduceSplitType == ProduceSplitType.Final;
        foreach (var owned in run.Transaction.All<UserProduceGrowthPanel>().Where(g => g.Enable).OrderBy(g => g.ProduceGrowthPanelId, StringComparer.Ordinal))
        {
            var panel = run.Master.All<Master.ProduceGrowthPanel>().FirstOrDefault(g => g.Id == owned.ProduceGrowthPanelId && g.Level == owned.Level);
            if (panel is null || !sheets.Contains(panel.ProduceGrowthPanelSheetId))
            {
                continue;
            }
            var applies = final ? panel.ProduceSplitType == ProduceSplitType.Final : panel.ProduceSplitType != ProduceSplitType.Final;
            if (!applies)
            {
                continue;
            }
            var origin = new ProduceTriggerOrigin { OriginType = ProduceTriggerOriginType.ProduceGrowthPanel, OriginOwnerId = panel.Id };
            foreach (var effectId in panel.ProduceEffectIds)
            {
                if (run.Master.Find<Master.ProduceEffect>(effectId) is { } effect)
                {
                    Effects.Apply(run, effect, origin, null, logger);
                }
            }
        }
    }

    public static void ApplyLevelChanges(ProduceRun run, Common.SelectionMemory selection)
    {
        var p = run.Progress;
        var saved = selection.ActivateProduceGrowthPanelIds.Zip(selection.ActivateProduceGrowthPanelLevels).ToDictionary(x => x.First, x => x.Second, StringComparer.Ordinal);
        foreach (var owned in run.Transaction.All<UserProduceGrowthPanel>().Where(g => g.Enable))
        {
            var before = saved.GetValueOrDefault(owned.ProduceGrowthPanelId);
            if (before == owned.Level)
            {
                continue;
            }
            var panelBefore = run.Master.All<Master.ProduceGrowthPanel>().FirstOrDefault(g => g.Id == owned.ProduceGrowthPanelId && g.Level == before);
            var panelAfter = run.Master.All<Master.ProduceGrowthPanel>().FirstOrDefault(g => g.Id == owned.ProduceGrowthPanelId && g.Level == owned.Level);
            if (panelAfter is null || panelAfter.ProduceSplitType == ProduceSplitType.Final)
            {
                continue;
            }
            foreach (var (effectId, sign) in panelAfter.ProduceEffectIds.Select(e => (e, 1)).Concat((panelBefore?.ProduceEffectIds ?? []).Select(e => (e, -1))))
            {
                if (run.Master.Find<Master.ProduceEffect>(effectId) is not { } effect)
                {
                    continue;
                }
                var value = sign * effect.EffectValueMin;
                switch (effect.ProduceEffectType)
                {
                    case ProduceEffectType.VocalAddition: p.Vocal += value; break;
                    case ProduceEffectType.DanceAddition: p.Dance += value; break;
                    case ProduceEffectType.VisualAddition: p.Visual += value; break;
                    case ProduceEffectType.VocalGrowthRateAddition: p.VocalGrowthRatePermil += value; break;
                    case ProduceEffectType.DanceGrowthRateAddition: p.DanceGrowthRatePermil += value; break;
                    case ProduceEffectType.VisualGrowthRateAddition: p.VisualGrowthRatePermil += value; break;
                    case ProduceEffectType.LessonSpChangeRatePermilAddition:
                        p.LessonVocalSpChangeRatePermil += value;
                        p.LessonDanceSpChangeRatePermil += value;
                        p.LessonVisualSpChangeRatePermil += value;
                        break;
                }
            }
        }
    }

    public static void Unlock(Misuzu.Server.State.UserTransaction tx, Misuzu.Server.State.MasterStore master, string panelId, int afterLevel)
    {
        var panel = master.All<Master.ProduceGrowthPanel>().FirstOrDefault(g => g.Id == panelId && g.Level == afterLevel)
            ?? throw GameErrorException.Invalid($"growth panel {panelId} has no level {afterLevel}");
        var sheet = master.Find<Master.ProduceGrowthPanelSheet>(panel.ProduceGrowthPanelSheetId)
            ?? throw GameErrorException.NotFound(panel.ProduceGrowthPanelSheetId);
        var owned = tx.All<UserProduceGrowthPanel>().FirstOrDefault(g => g.ProduceGrowthPanelId == panelId);
        var current = owned?.Level ?? 0;
        if (afterLevel <= current)
        {
            throw GameErrorException.Invalid($"growth panel {panelId} is already level {current}");
        }
        var cost = master.All<Master.ProduceGrowthPanel>().Where(g => g.Id == panelId && g.Level > current && g.Level <= afterLevel).Sum(g => g.UnlockItemQuantity);
        Misuzu.Server.State.Inventory.Consume(tx, sheet.UnlockItemId, cost);
        tx.Put(new UserProduceGrowthPanel { ProduceGrowthPanelId = panelId, Level = afterLevel, Enable = owned?.Enable ?? true });
    }

    public static void Change(Misuzu.Server.State.UserTransaction tx, string panelId, bool enable)
    {
        var owned = tx.All<UserProduceGrowthPanel>().FirstOrDefault(g => g.ProduceGrowthPanelId == panelId)
            ?? throw GameErrorException.NotFound($"growth panel {panelId}");
        owned.Enable = enable;
        tx.Put(owned);
    }
}
