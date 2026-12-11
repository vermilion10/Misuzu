using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;

namespace Misuzu.Server.Daily;

public static class LoginBonus
{
    private const string Table = "LoginBonusNormal";
    private const int MilestoneInterval = 50;
    private const int MilestoneJewel = 1000;

    public static void Login(UserTransaction tx)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        tx.Put(new UserTime { TimeType = TimeType.LastLoginTime, DataOfTime = now });
        var login = tx.Find<UserCount>(CountType.Login);
        if (login is null || login.UpdatedTime == 0 || Counters.Day(login.UpdatedTime) != Counters.Day(tx.Now))
        {
            Counters.Increment(tx, CountType.Login);
            tx.Track(MissionType.IncrementLoginCount, 1);
        }
        tx.MissionRefresh = true;
    }

    public static LoginBonusCheckResponse Check(UserTransaction tx, ReplayStore replay)
    {
        var response = new LoginBonusCheckResponse();
        var template = Template(replay);
        var state = tx.FindLocal<UserCount>(Table, "state") ?? new UserCount { Type = CountType.Login, TotalCount = template?.Days ?? 0 };
        var days = (int)(tx.Find<UserCount>(CountType.Login)?.TotalCount ?? 0);
        var claimedToday = state.UpdatedTime > 0 && Counters.Day(state.UpdatedTime) == Counters.Day(tx.Now);
        Common.Reward? milestone = null;
        if (!claimedToday)
        {
            if (template is { Rewards.Count: > 0 })
            {
                var day = (int)(state.TotalCount % template.Rewards.Count) + 1;
                var reward = template.Rewards[day - 1];
                Gifts.Send(tx, reward.ResourceType, reward.ResourceId, reward.Quantity, $"「{template.Name}」{day}日目で獲得した報酬です");
                var info = template.Clone();
                info.Days = day;
                response.List.Add(info);
                state.TotalCount = day;
            }
            state.UpdatedTime = tx.Now.ToUnixTimeMilliseconds();
            tx.PutLocal(Table, state, "state");
            milestone = Milestone(tx, days);
        }
        var next = (days / MilestoneInterval + 1) * MilestoneInterval;
        response.TotalInfo = new LoginBonusCheckResponse.Types.TotalInfo
        {
            Days = days,
            NextDays = next,
            NextReward = new Common.Reward { ResourceType = ResourceType.JewelTotal, Quantity = MilestoneJewel },
        };
        if (milestone is not null)
        {
            response.TotalInfo.Reward = milestone;
        }
        return response;
    }

    public static void ResetToday(UserTransaction tx)
    {
        if (tx.FindLocal<UserCount>(Table, "state") is { } state)
        {
            state.UpdatedTime = 0;
            tx.PutLocal(Table, state, "state");
        }
        if (tx.Find<UserCount>(CountType.Login) is { } login && login.UpdatedTime > 0)
        {
            login.UpdatedTime -= (long)TimeSpan.FromDays(1).TotalMilliseconds;
            tx.Put(login);
        }
    }

    public static void Confirm(UserTransaction tx)
    {
        var received = tx.Find<UserCount>(CountType.ReceivedTotalLoginBonus);
        if (received is null)
        {
            return;
        }
        var confirmed = tx.Find<UserCount>(CountType.ConfirmedTotalLoginBonus) ?? new UserCount { Type = CountType.ConfirmedTotalLoginBonus };
        if (confirmed.TotalCount != received.TotalCount)
        {
            confirmed.TotalCount = received.TotalCount;
            confirmed.UpdatedTime = tx.Now.ToUnixTimeMilliseconds();
            tx.Put(confirmed);
        }
    }

    private static Common.Reward? Milestone(UserTransaction tx, int days)
    {
        if (days == 0 || days % MilestoneInterval != 0)
        {
            return null;
        }
        var received = tx.Find<UserCount>(CountType.ReceivedTotalLoginBonus) ?? new UserCount { Type = CountType.ReceivedTotalLoginBonus };
        if (received.TotalCount >= days)
        {
            return null;
        }
        received.TotalCount = days;
        received.UpdatedTime = tx.Now.ToUnixTimeMilliseconds();
        tx.Put(received);
        Gifts.Send(tx, ResourceType.JewelTotal, "", MilestoneJewel, $"累積ログイン{days}日目で獲得した報酬です");
        return new Common.Reward { ResourceType = ResourceType.JewelTotal, Quantity = MilestoneJewel };
    }

    private static LoginBonusCheckResponse.Types.Info? Template(ReplayStore replay)
    {
        return replay.Every("/client.api.LoginBonus/Check")
            .OfType<LoginBonusCheckResponse>()
            .SelectMany(r => r.List)
            .FirstOrDefault(i => i.Type == LoginBonusType.Normal);
    }
}
