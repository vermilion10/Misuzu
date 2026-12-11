using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Daily;

public static class ActionPoints
{
    public static UserActionPoint Settle(UserTransaction tx, MasterStore master)
    {
        var setting = master.All<Master.Setting>().First();
        var points = tx.Single<UserActionPoint>();
        var now = tx.Now.ToUnixTimeMilliseconds();
        var interval = Math.Max(1, setting.ActionPointRecoveryMinutes) * 60_000L;
        if (points.Quantity >= setting.ActionPointMaxValue || points.QuantityUpdateTime <= 0)
        {
            points.QuantityUpdateTime = now;
            return points;
        }
        var recovered = (now - points.QuantityUpdateTime) / interval;
        if (points.Quantity + recovered >= setting.ActionPointMaxValue)
        {
            points.Quantity = setting.ActionPointMaxValue;
            points.QuantityUpdateTime = now;
        }
        else if (recovered > 0)
        {
            points.Quantity += (int)recovered;
            points.QuantityUpdateTime += recovered * interval;
        }
        return points;
    }

    public static void Spend(UserTransaction tx, MasterStore master, int amount)
    {
        var points = Settle(tx, master);
        if (points.Quantity < amount)
        {
            throw GameErrorException.Invalid($"not enough action points: {points.Quantity} < {amount}");
        }
        points.Quantity -= amount;
        tx.Put(points);
        tx.Track(MissionType.IncrementConsumeActionPoint, amount);
    }

    public static void Add(UserTransaction tx, MasterStore master, int amount)
    {
        var points = Settle(tx, master);
        points.Quantity += amount;
        tx.Put(points);
    }
}
