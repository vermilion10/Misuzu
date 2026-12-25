using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class EasyMode
{
    public static IReadOnlyList<string> Items(UserTransaction tx, MasterStore master, Master.ProduceGroup group, Master.Produce produce, string characterId, int bondLevel)
    {
        var preference = tx.Single<UserPreference>();
        var enabled = group.Type switch
        {
            ProduceType.NextIdolAudition => preference.ProduceNextIdolAuditionProEasyMode,
            ProduceType.HatsuboshiIdolFestival => preference.ProduceHatsuboshiIdolFestivalEasyMode,
            _ => false,
        };
        return enabled && Available(tx, master, group, produce, characterId, bondLevel) ? produce.EasyProduceItemIds : [];
    }

    public static bool Available(UserTransaction tx, MasterStore master, Master.ProduceGroup group, Master.Produce produce, string characterId, int bondLevel)
    {
        var setting = master.All<Master.Setting>().First();
        var open = group.Type switch
        {
            ProduceType.NextIdolAudition => setting.ProduceNextIdolAuditionProEasyModeConditionSetID,
            ProduceType.HatsuboshiIdolFestival => setting.ProduceHatsuboshiIdolFestivalEasyModeConditionSetID,
            _ => null,
        };
        return open is not null && produce.EasyProduceItemIds.Count > 0
            && Conditions.Met(tx, master, open)
            && Conditions.Met(tx, master, produce.EasyConditionSetId, characterId, bondLevel);
    }

    public static bool IsEasy(MasterStore master, string produceItemId) => master.Find<Master.ProduceItem>(produceItemId) is { IsEasy: true };

    public static bool Is(ProduceRun run) => run.Progress.ProduceItems.Any(i => IsEasy(run.Master, i.ProduceItemId));

    public static bool Recommend(ProduceRun run)
    {
        var p = run.Progress;
        return p.IsFailedProduce && !Is(run)
            && Available(run.Transaction, run.Master, run.Master.Get<Master.ProduceGroup>(p.ProduceGroupId), run.Produce, p.CharacterId, p.StartDearnessLevel);
    }

    public static bool UpgradeSupportEventCards(UserTransaction tx, MasterStore master)
    {
        return !tx.Single<UserPreference>().ProduceDisableSupportCardEventProduceCardUpgrade
            && Conditions.Met(tx, master, master.All<Master.Setting>().First().ProduceSupportCardEventProduceCardUpgradeConditionSetID);
    }
}
