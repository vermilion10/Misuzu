using Campus.Common.Proto.Client.Enums;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class SupportUpgrades
{
    public static void Apply(ProduceRun run)
    {
        foreach (var row in run.SupportCards)
        {
            if (run.Master.Find<Master.SupportCard>(row.SupportCardId) is not { } card)
            {
                continue;
            }
            var bonus = row.ProduceSkills.Where(s => s.TriggerCount > 0)
                .Select(s => run.Master.Find<Master.ProduceSkill>(s.Id, s.Level)).OfType<Master.ProduceSkill>()
                .SelectMany(s => new[] { s.ProduceEffectId1, s.ProduceEffectId2, s.ProduceEffectId3 }).Where(id => id.Length > 0)
                .Select(id => run.Master.Find<Master.ProduceEffect>(id)).OfType<Master.ProduceEffect>()
                .Where(e => e.ProduceEffectType == ProduceEffectType.SupportCardProduceCardUpgradeProbabilityUp)
                .Sum(e => e.EffectValueMin);
            row.ProduceCardUpgradePermil = card.ProduceCardUpgradePermil * (1000 + bonus) / 1000;
        }
        run.SaveSupportCards();
    }
}
