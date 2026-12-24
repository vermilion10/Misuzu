using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf.Collections;
using static Misuzu.Server.Refine.RefineRewardKind;

namespace Misuzu.Server.Refine;

public static class RefinePresents
{
    public const string StartAction = "start-get_pick3";
    public const string LessonAction = "lesson-get_pick3";
    public const string ParkAction = "audition-get_park";

    private const int ColumnCount = 3;
    private const int KeepPairPermil = 500;
    private const string PairCounter = "pair";

    private static readonly HashSet<int> ExtraParkSections = [3, 7];

    private static readonly (RefineRewardKind First, RefineRewardKind Second, int Weight)[][] StartSlots =
    [
        [(CardR, CardSr, 3), (CardR, CardR, 1)],
        [(CardR, CardSr, 3), (CardR, CardR, 1)],
    ];

    private static readonly (RefineRewardKind First, RefineRewardKind Second, int Weight)[][] LessonSlots =
    [
        [(CardSr, DrinkSsr, 3), (CardR, SubItem, 3), (CardSr, DrinkSr, 3), (CardR, DrinkSsr, 3), (RefineCardR, SubItem, 1)],
        [(CardR, ItemSr, 3), (CardR, CardSsr, 3), (CardSr, ItemR, 3), (RefineCardR, ItemSr, 1), (RefineCardSr, ItemR, 1), (ItemR, SubItem, 1)],
        [(ItemR, SubItem, 1), (ItemSr, DrinkR, 1)],
    ];

    public static int ParkCount(int sectionNumber) => ExtraParkSections.Contains(sectionNumber) ? 2 : 1;

    public static void StartGroup(RefineRun run)
    {
        run.RequireAction(RefineActionType.SelectPresentGroup, RefineActionStatusType.Start);
        run.DeleteRows<UserRefineProgressPresent>();
        for (var number = 1; number <= Slots(run).Length; number++)
        {
            var row = new UserRefineProgressPresent { Number = number, PickCount = 1 };
            if (number == 1)
            {
                Fill(run, row);
            }
            run.Transaction.Put(row);
        }
        run.Progress.ActionStatusType = RefineActionStatusType.End;
    }

    public static List<ProduceRewardResult> ReceiveGroup(RefineRun run, int number, int column, IReadOnlyList<int> rewardIndexes)
    {
        run.RequireAction(RefineActionType.SelectPresentGroup, RefineActionStatusType.End);
        var row = Row(run, number);
        if (column < 0 || column >= row.Rewards.Count || rewardIndexes.Any(i => i is < 0 or > 1) || rewardIndexes.Distinct().Count() != rewardIndexes.Count)
        {
            throw GameErrorException.Invalid($"refine present {number} column {column} [{string.Join(",", rewardIndexes)}]");
        }
        var provided = rewardIndexes.Select(i => run.Grant(i == 0 ? row.Rewards[column] : row.Rewards2[column])).OfType<ProduceRewardResult>().ToList();
        row.Received = true;
        row.RewardIndexes.Add(column);
        run.Transaction.Put(row);
        if (run.Transaction.Find<UserRefineProgressPresent>(number + 1) is { Received: false } next)
        {
            Fill(run, next);
            run.Transaction.Put(next);
        }
        return provided;
    }

    public static void RerollGroup(RefineRun run, int number, int column)
    {
        run.RequireAction(RefineActionType.SelectPresentGroup, RefineActionStatusType.End);
        var row = Row(run, number);
        if (column < 0 || column >= row.Rewards.Count)
        {
            throw GameErrorException.Invalid($"refine present {number} reroll {column}");
        }
        run.SpendReroll();
        var slot = Slots(run)[number - 1];
        var pair = run.Random.Next(1000) < KeepPairPermil ? slot[Math.Clamp(run.Counter(PairCounter), 0, slot.Length - 1)] : slot[Roll(run, slot)];
        var shown = row.Rewards.Concat(row.Rewards2).Select(r => r.ResourceId).ToHashSet(StringComparer.Ordinal);
        row.Rewards[column] = RefineRewards.Draw(run, pair.First, shown);
        row.Rewards2[column] = RefineRewards.Draw(run, pair.Second, shown);
        run.Transaction.Put(row);
    }

    public static void EndGroup(RefineRun run)
    {
        run.RequireAction(RefineActionType.SelectPresentGroup, RefineActionStatusType.End);
        Finish(run);
    }

    public static void StartParks(RefineRun run)
    {
        run.RequireAction(RefineActionType.SelectPresent, RefineActionStatusType.Start);
        run.DeleteRows<UserRefineProgressPresent>();
        var row = new UserRefineProgressPresent { Number = 1, PickCount = 1 };
        var pool = ParkPool(run, []);
        while (row.Rewards.Count < ColumnCount && pool.Count > 0)
        {
            var park = run.Pick(pool);
            pool.Remove(park);
            row.Rewards.Add(Park(park));
        }
        run.Transaction.Put(row);
        run.Progress.ActionStatusType = RefineActionStatusType.End;
    }

    public static List<ProduceRewardResult> ReceiveParks(RefineRun run, int number, IReadOnlyList<int> rewardIndexes)
    {
        run.RequireAction(RefineActionType.SelectPresent, RefineActionStatusType.End);
        var row = Row(run, number);
        if (rewardIndexes.Count != Math.Max(1, row.PickCount) || rewardIndexes.Distinct().Count() != rewardIndexes.Count || rewardIndexes.Any(i => i < 0 || i >= row.Rewards.Count))
        {
            throw GameErrorException.Invalid($"refine park pick [{string.Join(",", rewardIndexes)}]");
        }
        var provided = new List<ProduceRewardResult>();
        row.Received = true;
        row.RewardIndexes.AddRange(rewardIndexes);
        run.Transaction.Put(row);
        foreach (var reward in rewardIndexes.Select(i => row.Rewards[i]))
        {
            run.Progress.RefineParkIds.Add(reward.ResourceId);
            provided.Add(reward.Clone());
            RefineEffects.ApplyPark(run, reward.ResourceId);
        }
        return provided;
    }

    public static void RerollPark(RefineRun run, int number, int index)
    {
        run.RequireAction(RefineActionType.SelectPresent, RefineActionStatusType.End);
        var row = Row(run, number);
        if (index < 0 || index >= row.Rewards.Count)
        {
            throw GameErrorException.Invalid($"refine park reroll {index}");
        }
        var pool = ParkPool(run, row.Rewards);
        if (pool.Count == 0)
        {
            throw GameErrorException.Invalid("no other refine park is left");
        }
        run.SpendReroll();
        row.Rewards[index] = Park(run.Pick(pool));
        run.Transaction.Put(row);
    }

    public static void EndParks(RefineRun run)
    {
        run.RequireAction(RefineActionType.SelectPresent, RefineActionStatusType.End);
        RefineEffects.Skip(run);
        Finish(run);
    }

    private static void Finish(RefineRun run)
    {
        if (run.Transaction.All<UserRefineProgressPresent>().Any(r => !r.Received && r.Rewards.Count > 0))
        {
            throw GameErrorException.Invalid("a refine present is not received yet");
        }
        run.DeleteRows<UserRefineProgressPresent>();
        run.FinishAction();
    }

    private static UserRefineProgressPresent Row(RefineRun run, int number)
    {
        var row = run.Transaction.Find<UserRefineProgressPresent>(number) ?? throw GameErrorException.Invalid($"no refine present {number}");
        return !row.Received && row.Rewards.Count > 0 ? row : throw GameErrorException.Invalid($"refine present {number} is not open");
    }

    private static (RefineRewardKind First, RefineRewardKind Second, int Weight)[][] Slots(RefineRun run)
    {
        return run.Progress.Actions[0].ActionId.EndsWith(StartAction, StringComparison.Ordinal) ? StartSlots : LessonSlots;
    }

    private static int Roll(RefineRun run, (RefineRewardKind First, RefineRewardKind Second, int Weight)[] slot)
    {
        var roll = run.Random.Next(slot.Sum(p => p.Weight));
        var index = 0;
        while (roll >= slot[index].Weight)
        {
            roll -= slot[index++].Weight;
        }
        return index;
    }

    private static void Fill(RefineRun run, UserRefineProgressPresent row)
    {
        var slot = Slots(run)[row.Number - 1];
        var index = Roll(run, slot);
        run.SetCounter(PairCounter, index);
        var shown = new HashSet<string>(StringComparer.Ordinal);
        for (var column = 0; column < ColumnCount; column++)
        {
            row.Rewards.Add(RefineRewards.Draw(run, slot[index].First, shown));
            row.Rewards2.Add(RefineRewards.Draw(run, slot[index].Second, shown));
        }
    }

    private static List<string> ParkPool(RefineRun run, RepeatedField<ProduceRewardResult> shown)
    {
        return run.Season.RefineParkIds.Where(id => !run.Progress.RefineParkIds.Contains(id) && shown.All(r => r.ResourceId != id)).ToList();
    }

    private static ProduceRewardResult Park(string id) => new() { ResourceType = ProduceResourceType.RefinePark, ResourceId = id, Quantity = 1 };
}
