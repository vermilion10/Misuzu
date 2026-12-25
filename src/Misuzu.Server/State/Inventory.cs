using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Common = Campus.Common.Proto.Client.Common;

namespace Misuzu.Server.State;

public static class Inventory
{
    public static void ConsumeJewels(UserTransaction tx, long amount)
    {
        if (amount <= 0)
        {
            return;
        }
        var balance = tx.Single<UserBalance>();
        if ((long)balance.FreeBalance + balance.PaidBalance < amount)
        {
            throw GameErrorException.Invalid($"not enough jewels ({amount})");
        }
        var free = (int)Math.Min(balance.FreeBalance, amount);
        balance.FreeBalance -= free;
        balance.PaidBalance -= (int)(amount - free);
        tx.Put(balance);
    }

    public static void ConsumePaidJewels(UserTransaction tx, long amount)
    {
        if (amount <= 0)
        {
            return;
        }
        var balance = tx.Single<UserBalance>();
        if (balance.PaidBalance < amount)
        {
            throw GameErrorException.Invalid($"not enough paid jewels ({amount})");
        }
        balance.PaidBalance -= (int)amount;
        tx.Put(balance);
    }

    public static void Consume(UserTransaction tx, string itemId, long amount)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        var stacks = tx.All<UserItem>()
            .Where(item => item.ItemId == itemId && item.Quantity > 0 && (item.ExpiryTime == 0 || item.ExpiryTime > now))
            .OrderBy(item => item.ExpiryTime == 0 ? long.MaxValue : item.ExpiryTime)
            .ToList();
        if (stacks.Sum(item => item.Quantity) < amount)
        {
            throw GameErrorException.Invalid($"not enough {itemId}");
        }
        foreach (var stack in stacks)
        {
            var used = Math.Min(stack.Quantity, amount);
            stack.Quantity -= used;
            amount -= used;
            tx.Put(stack);
            if (amount == 0)
            {
                break;
            }
        }
    }
}

public static class Counters
{
    private static readonly TimeSpan DailyResetOffset = TimeSpan.FromHours(4);

    public static DateTime Day(DateTimeOffset time) => time.ToOffset(DailyResetOffset).Date;

    public static DateTime Day(long unixMilliseconds) => Day(DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds));

    public static long DailyCount(UserTransaction tx, CountType type)
    {
        var count = tx.Find<UserCount>(type);
        if (count is null || count.UpdatedTime == 0)
        {
            return 0;
        }
        return Day(count.UpdatedTime) == Day(tx.Now) ? count.DailyCount : 0;
    }

    public static UserCount Increment(UserTransaction tx, CountType type)
    {
        var count = tx.Find<UserCount>(type) ?? new UserCount { Type = type };
        count.TotalCount++;
        count.DailyCount = count.UpdatedTime > 0 && Day(count.UpdatedTime) == Day(tx.Now) ? count.DailyCount + 1 : 1;
        count.UpdatedTime = tx.Now.ToUnixTimeMilliseconds();
        tx.Put(count);
        return count;
    }
}

public static class Grants
{
    public static Common.RewardResult Item(UserTransaction tx, string itemId, int quantity)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        var before = tx.All<UserItem>().Where(i => i.ItemId == itemId && (i.ExpiryTime == 0 || i.ExpiryTime > now)).Sum(i => i.Quantity);
        var stack = tx.All<UserItem>().FirstOrDefault(i => i.ItemId == itemId && i.ExpiryTime == 0) ?? new UserItem { ItemId = itemId };
        stack.Quantity += quantity;
        tx.Put(stack);
        return new Common.RewardResult { ResourceType = ResourceType.Item, ResourceId = itemId, Quantity = quantity, BeforeQuantity = before, AfterQuantity = before + quantity, IsNew = before == 0 };
    }

    public static Common.RewardResult Jewel(UserTransaction tx, int quantity)
    {
        var balance = tx.Single<UserBalance>();
        var before = (long)balance.FreeBalance + balance.PaidBalance;
        balance.FreeBalance += quantity;
        tx.Put(balance);
        return new Common.RewardResult { ResourceType = ResourceType.JewelTotal, Quantity = quantity, BeforeQuantity = before, AfterQuantity = before + quantity };
    }

    private static Common.RewardResult CardSkin(UserTransaction tx, string skinId)
    {
        var owned = tx.Find<UserProduceCardSkin>(skinId) is not null;
        if (!owned)
        {
            tx.Put(new UserProduceCardSkin { ProduceCardSkinId = skinId });
        }
        return new Common.RewardResult { ResourceType = ResourceType.ProduceCardSkin, ResourceId = skinId, Quantity = 1, BeforeQuantity = owned ? 1 : 0, AfterQuantity = 1, IsNew = !owned };
    }

    public static bool CanGrant(ResourceType type) => type is ResourceType.Item or ResourceType.JewelTotal or ResourceType.ProduceCardSkin;

    public static Common.RewardResult Resource(UserTransaction tx, ResourceType type, string resourceId, int quantity)
    {
        return type switch
        {
            ResourceType.Item => Item(tx, resourceId, quantity),
            ResourceType.JewelTotal => Jewel(tx, quantity),
            ResourceType.ProduceCardSkin => CardSkin(tx, resourceId),
            _ => throw GameErrorException.Invalid($"cannot grant {type} {resourceId}"),
        };
    }
}
