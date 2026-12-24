using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;

namespace Misuzu.Server.Produce;

public static class Present
{
    private const int ChoiceCount = 3;
    private const int CardUpgradePermil = 600;
    private const int VoteBonusProducePoint = 30;

    public static void Prepare(ProduceRun run)
    {
        if (FirstStar.Is(run))
        {
            run.Progress.StepId = FirstStar.PresentId(run);
            return;
        }
        if (Hif.Is(run))
        {
            run.Progress.StepId = Hif.PresentId(run);
            return;
        }
        var period = Business.Period(run);
        var produce = run.Progress.ProduceId.Replace('-', '_');
        var schedules = run.Transaction.All<UserProduceProgressSchedule>();
        var index = schedules.Count(s => s.StepNumber < run.Progress.StepNumber && s.SelectedStepType == ProduceStepType.FanPresent && Period(run, s.StepNumber) == period) + 1;
        run.Progress.StepId = $"present_result-{produce}-{period}-{index}";
    }

    public static void Start(ProduceRun run)
    {
        run.Transaction.DeleteAll(UserTables.For<UserProduceProgressPresent>());
        var period = Business.Period(run);
        var rows = new List<UserProduceProgressPresent>
        {
            Itself(1, ProduceResourceType.ProducePoint, FirstStar.Is(run) ? FirstStar.PresentProducePoint : Hif.Is(run) ? Hif.PresentProducePoint : period == 1 ? 40 : 80),
            Choice(2, RewardPools.RandomDrinks(run, ChoiceCount, RushRun.Drinks(run))),
            Choice(3, OfferCards(run, ChoiceCount)),
        };
        if (run.Progress.VoteCount > 0 || run.Progress.ProduceGroupId == "produce_group-002")
        {
            var bonus = Itself(4, ProduceResourceType.ProducePoint, VoteBonusProducePoint);
            bonus.IsVoteBonus = true;
            rows.Add(bonus);
        }
        foreach (var row in rows)
        {
            run.Transaction.Put(row);
        }
        run.Progress.InProgressStep = true;
    }

    public static IReadOnlyList<ProduceRewardResult> Receive(ProduceRun run, int positionNumber, IReadOnlyList<int> rewardIndexes)
    {
        var row = run.Transaction.All<UserProduceProgressPresent>().FirstOrDefault(r => r.PositionNumber == positionNumber)
            ?? throw GameErrorException.Invalid($"no present at {positionNumber}");
        if (row.Received)
        {
            throw GameErrorException.Invalid($"present {positionNumber} was already received");
        }
        var picks = rewardIndexes.Where(i => i >= 0 && i < row.Rewards.Count).Distinct().Take(Math.Max(1, row.PickCount)).ToList();
        if (picks.Count == 0 && row.DisplayType != ProduceDisplayType.Choice)
        {
            picks.Add(0);
        }
        var provided = new List<ProduceRewardResult>();
        foreach (var index in picks)
        {
            var reward = row.Rewards[index];
            var granted = Choices.Grant(run, new UserProduceProgressEffect.Types.Reward { ResourceType = reward.ResourceType, ResourceId = reward.ResourceId, ResourceLevel = reward.ResourceLevel, Quantity = reward.Quantity }, ProduceResourceOriginType.StepPresent);
            if (granted is not null)
            {
                provided.Add(granted);
            }
        }
        row.Received = true;
        row.RewardIndexes.Clear();
        row.RewardIndexes.AddRange(picks);
        run.Transaction.Put(row);
        return provided;
    }

    public static List<UserProduceProgressEffect.Types.Reward> OfferCards(ProduceRun run, int count, IReadOnlySet<string>? replaced = null)
    {
        var cards = RushRun.OffersCards(run) ? RushRun.Cards(run, count, replaced) : [];
        if (cards.Count < count)
        {
            cards.AddRange(RewardPools.RandomCards(run, count - cards.Count, Business.Period(run), CardUpgradePermil));
        }
        return cards;
    }

    private static int Period(ProduceRun run, int stepNumber)
    {
        var layout = ProduceLayouts.For(run.Progress.ProduceId);
        return layout is null ? 1 : Math.Clamp(layout.Take(Math.Max(0, stepNumber - 1)).Count(w => w.AuditionChoices > 0) + 1, 1, 3);
    }

    private static UserProduceProgressPresent Itself(int position, ProduceResourceType type, int quantity)
    {
        var row = new UserProduceProgressPresent { PositionNumber = position, DisplayType = ProduceDisplayType.Itself, RewardCount = 1, PickCount = 1 };
        row.Rewards.Add(new UserProduceProgressPresent.Types.Reward { ResourceType = type, Quantity = quantity });
        return row;
    }

    private static UserProduceProgressPresent Choice(int position, IEnumerable<UserProduceProgressEffect.Types.Reward> rewards)
    {
        var row = new UserProduceProgressPresent { PositionNumber = position, DisplayType = ProduceDisplayType.Choice, PickCount = 1 };
        foreach (var reward in rewards)
        {
            row.Rewards.Add(new UserProduceProgressPresent.Types.Reward { ResourceType = reward.ResourceType, ResourceId = reward.ResourceId, ResourceLevel = reward.ResourceLevel, Quantity = Math.Max(1, reward.Quantity) });
        }
        row.RewardCount = row.Rewards.Count;
        return row;
    }
}
