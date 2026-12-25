using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.State;

public static class Conditions
{
    public static bool Met(UserTransaction tx, MasterStore master, string conditionSetId, string characterId = "", int? bondLevel = null)
    {
        if (conditionSetId.Length == 0)
        {
            return true;
        }
        var rows = master.All<Master.ConditionSet>().Where(c => c.Id == conditionSetId).ToList();
        if (rows.Count == 0)
        {
            return false;
        }
        var results = rows.Select(row => Row(tx, master, row, characterId, bondLevel));
        return rows[0].ConditionOperatorType == ConditionOperatorType.Or ? results.Any(ok => ok) : results.All(ok => ok);
    }

    private static bool Row(UserTransaction tx, MasterStore master, Master.ConditionSet row, string characterId, int? bondLevel)
    {
        switch (row.ConditionType)
        {
            case ConditionType.TimeTerm:
                var now = tx.Now.ToUnixTimeMilliseconds();
                return (row.BeforeTime == 0 || row.BeforeTime <= now) && (row.AfterTime == 0 || now <= row.AfterTime);
            case ConditionType.NegativeSet:
                return !Met(tx, master, row.ResourceId1, characterId, bondLevel);
            case ConditionType.ProducerLevel:
                return InRange(row, Progression.Level(master, tx.Single<UserProfile>().Exp));
            case ConditionType.DearnessLevel:
                var target = row.ResourceId1.Length > 0 ? row.ResourceId1 : characterId;
                return InRange(row, target == characterId && bondLevel is { } level ? level : Progression.BondLevel(tx, target));
            case ConditionType.IdolCard:
                return tx.Find<UserIdolCard>(row.ResourceId1) is not null;
            case ConditionType.Costume:
                return tx.Find<UserCostume>(row.ResourceId1) is not null;
            case ConditionType.CostumeHead:
                return tx.Find<UserCostumeHead>(row.ResourceId1) is not null;
            case ConditionType.Set:
                return Met(tx, master, row.ResourceId1, characterId, bondLevel);
            case ConditionType.StoryRead:
                return tx.Find<UserStory>(row.ResourceId1) is { Read: true };
            case ConditionType.ShopItemPurchase:
                return InRange(row, tx.Find<UserShopItem>(row.ResourceId2)?.PurchasedCount ?? 0);
            case ConditionType.MissionFirstThresholdClearHour:
                return tx.Find<UserMission>(row.ResourceId1) is { FirstThresholdClearTime: > 0 } mission && InRange(row, (tx.Now.ToUnixTimeMilliseconds() - mission.FirstThresholdClearTime + 3_599_999) / 3_600_000);
            default:
                return false;
        }
    }

    private static bool InRange(Master.ConditionSet row, long value)
    {
        return row.MinMaxType switch
        {
            ConditionMinMaxType.Min => value >= row.Min,
            ConditionMinMaxType.Max => value <= row.Max,
            ConditionMinMaxType.MinMax => value >= row.Min && value <= row.Max,
            _ => value >= row.Min && (row.Max == 0 || value <= row.Max),
        };
    }
}
