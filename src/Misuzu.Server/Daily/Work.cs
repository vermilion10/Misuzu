using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Daily;

public sealed class Work(MasterStore master, Random random)
{
    private Master.Setting Setting => master.All<Master.Setting>().First();

    public WorkTopResponse Top(UserTransaction tx)
    {
        InitializeDay(tx);
        var response = new WorkTopResponse();
        response.FinishResults.AddRange(FinishDone(tx));
        return response;
    }

    public WorkFinishResponse Finish(UserTransaction tx)
    {
        var response = new WorkFinishResponse();
        response.FinishResults.AddRange(FinishDone(tx));
        return response;
    }

    public void Start(UserTransaction tx, WorkStartRequest request)
    {
        if (master.All<Master.WorkTime>().All(t => t.Type != request.Type || t.DurationMinutes != request.DurationMinutes))
        {
            throw GameErrorException.Invalid($"work {request.Type} for {request.DurationMinutes} minutes");
        }
        if (master.Find<Master.Character>(request.CharacterId) is null)
        {
            throw GameErrorException.NotFound($"character {request.CharacterId}");
        }
        var work = tx.Find<UserWork>(request.Type) ?? new UserWork { Type = request.Type, Level = 1 };
        if (work.StartedTime > 0)
        {
            throw GameErrorException.Invalid($"work {request.Type} is already running");
        }
        if (tx.All<UserWork>().Any(w => w.Type != request.Type && w.StartedTime > 0 && w.CharacterId == request.CharacterId))
        {
            throw GameErrorException.Invalid($"{request.CharacterId} is already working");
        }
        InitializeDay(tx);
        work.DurationMinutes = request.DurationMinutes;
        work.CharacterId = request.CharacterId;
        work.CharacterDearnessLevel = DearnessLevel(tx, request.CharacterId);
        work.StartedTime = tx.Now.ToUnixTimeMilliseconds();
        work.FixedIsExcellent = tx.Find<UserWorkCharacter>(request.CharacterId)?.IsFine == true;
        tx.Put(work);
        string[] character = [request.CharacterId];
        tx.Track(MissionType.IncrementWorkCount, 1, character, null, character);
        tx.Track(MissionType.IncrementWorkDurationHour, request.DurationMinutes / 60, character, null, character);
    }

    public void Stop(UserTransaction tx, WorkType type)
    {
        var work = Running(tx, type);
        work.StartedTime = 0;
        work.FixedIsExcellent = false;
        tx.Put(work);
    }

    public WorkSkipResponse Skip(UserTransaction tx, WorkType type)
    {
        var work = Running(tx, type);
        var today = work.LastSkippedTime > 0 && Counters.Day(work.LastSkippedTime) == Counters.Day(tx.Now) ? work.SkipCount : 0;
        if (today >= Setting.WorkSkipLimit)
        {
            throw GameErrorException.Invalid($"work skip limit {Setting.WorkSkipLimit} reached");
        }
        var perStep = master.All<Master.WorkSkip>().FirstOrDefault(s => s.SkipCount == today + 1)?.ConsumeJewelQuantity ?? 0;
        var stepMs = Math.Max(1, Setting.WorkSkipConsumeMinutes) * 60_000L;
        var remainingMs = Math.Max(0, work.StartedTime + work.DurationMinutes * 60_000L - tx.Now.ToUnixTimeMilliseconds());
        var cost = (int)((remainingMs + stepMs - 1) / stepMs) * perStep;
        if (cost > 0)
        {
            var balance = tx.Single<UserBalance>();
            if ((long)balance.FreeBalance + balance.PaidBalance < cost)
            {
                throw GameErrorException.Invalid($"not enough jewels to skip ({cost})");
            }
            var free = Math.Min(balance.FreeBalance, cost);
            balance.FreeBalance -= free;
            balance.PaidBalance -= cost - free;
            tx.Put(balance);
        }
        work.SkipCount = today + 1;
        work.LastSkippedTime = tx.Now.ToUnixTimeMilliseconds();
        return new WorkSkipResponse { FinishResult = Complete(tx, work) };
    }

    public MoneyReceiveResponse ReceiveMoney(UserTransaction tx)
    {
        var money = tx.Single<UserMoney>();
        var now = tx.Now.ToUnixTimeMilliseconds();
        var profile = tx.Single<UserProfile>();
        var level = Produce.ProduceStarter.ProducerLevel(master, profile.Exp);
        var rate = master.All<Master.Money>().Where(m => m.Level <= level).MaxBy(m => m.Level)
            ?? throw GameErrorException.Invalid($"no money rate for producer level {level}");
        var elapsed = money.LastReceivedTime > 0 ? Math.Max(0, now - money.LastReceivedTime) / 1000 : 0;
        var intervals = elapsed / (Math.Max(1, rate.MakeMinutes) * 60L);
        var made = (int)Math.Min(rate.MakeQuantityLimit, intervals * rate.MakeQuantity);
        if (elapsed < Setting.MoneyReceivableMinimumMinutes * 60L)
        {
            return new MoneyReceiveResponse { ElapsedTimeSeconds = (int)elapsed };
        }
        if (made > 0)
        {
            Grants.Item(tx, "item-money", made);
        }
        tx.Track(MissionType.IncrementReceiveMoney, made);
        money.LastReceivedTime = now;
        money.UnreceivedTotalQuantity = 0;
        money.UnreceivedTotalElapsedTimeSeconds = 0;
        tx.Put(money);
        return new MoneyReceiveResponse { Quantity = made, ElapsedTimeSeconds = (int)Math.Min(int.MaxValue, elapsed) };
    }

    private void InitializeDay(UserTransaction tx)
    {
        var stamp = tx.Find<UserTime>(TimeType.WorkLastInitializedTime);
        if (stamp is not null && stamp.DataOfTime > 0 && Counters.Day(stamp.DataOfTime) == Counters.Day(tx.Now))
        {
            return;
        }
        var setting = Setting;
        var fine = master.All<Master.Character>().Where(c => c.IsPlayable).Select(c => c.Id)
            .Where(_ => random.Next(1000) < setting.WorkFineProbabilityPermil)
            .Take(Math.Max(0, setting.WorkFineCharacterMaxCountInDay))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var character in master.All<Master.Character>().Where(c => c.IsPlayable))
        {
            var row = tx.Find<UserWorkCharacter>(character.Id) ?? new UserWorkCharacter { CharacterId = character.Id };
            var isFine = fine.Contains(character.Id);
            if (row.IsFine != isFine || tx.Find<UserWorkCharacter>(character.Id) is null)
            {
                row.IsFine = isFine;
                tx.Put(row);
            }
        }
        tx.Put(new UserTime { TimeType = TimeType.WorkLastInitializedTime, DataOfTime = tx.Now.ToUnixTimeMilliseconds() });
    }

    private IEnumerable<WorkFinishResult> FinishDone(UserTransaction tx)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        return tx.All<UserWork>()
            .Where(w => w.StartedTime > 0 && w.StartedTime + w.DurationMinutes * 60_000L <= now)
            .OrderBy(w => w.Type)
            .ToList()
            .Select(w => Complete(tx, w))
            .ToList();
    }

    private WorkFinishResult Complete(UserTransaction tx, UserWork work)
    {
        var definition = master.All<Master.Work>().First(w => w.Type == work.Type);
        var rewards = master.All<Master.WorkLevelReward>()
            .Where(r => r.Type == work.Type && r.DurationMinutes == work.DurationMinutes && r.Level == work.Level && r.DearnessLevel <= work.CharacterDearnessLevel)
            .MaxBy(r => r.DearnessLevel)
            ?? throw GameErrorException.Invalid($"no reward for {work.Type} level {work.Level} over {work.DurationMinutes} minutes");
        var excellent = work.FixedIsExcellent;
        var quantity = excellent ? rewards.RewardQuantity * Setting.WorkExcellentRewardQuantityCoefficientPermil / 1000 : rewards.RewardQuantity;
        var result = new WorkFinishResult { Type = work.Type, IsExcellent = excellent, IsFined = excellent };
        result.RewardResults.Add(Grants.Resource(tx, definition.RewardResourceType, definition.RewardResourceId, quantity));
        result.RewardResults.Add(Grants.Item(tx, "item-money", rewards.MoneyRewardQuantity));
        result.RewardResults.Add(AddFans(tx, work.CharacterId, rewards.FanRewardQuantity));

        var character = tx.Find<UserWorkCharacter>(work.CharacterId) ?? new UserWorkCharacter { CharacterId = work.CharacterId };
        character.TotalFinishCount++;
        tx.Put(character);
        work.TotalFinishCount++;
        work.StartedTime = 0;
        work.FixedIsExcellent = false;
        tx.Put(work);
        return result;
    }

    private static Common.RewardResult AddFans(UserTransaction tx, string characterId, int fans)
    {
        var character = tx.Find<UserCharacter>(characterId) ?? new UserCharacter { CharacterId = characterId };
        var before = character.FanCount;
        character.FanCount += fans;
        tx.Put(character);
        var profile = tx.Single<UserProfile>();
        profile.TotalFanCount += fans;
        tx.Put(profile);
        return new Common.RewardResult { ResourceType = ResourceType.FanCount, ResourceId = characterId, Quantity = fans, BeforeQuantity = before, AfterQuantity = character.FanCount };
    }

    private static UserWork Running(UserTransaction tx, WorkType type)
    {
        var work = tx.Find<UserWork>(type);
        return work is { StartedTime: > 0 } ? work : throw GameErrorException.Invalid($"work {type} is not running");
    }

    private static int DearnessLevel(UserTransaction tx, string characterId)
    {
        return tx.All<UserDearnessStory>().Where(s => s.CharacterId == characterId).Select(s => s.DearnessLevel).DefaultIfEmpty(0).Max();
    }
}
