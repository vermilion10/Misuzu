using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Contests;

public sealed class ContestSeasons(MasterStore master)
{
    public const string CoinItemId = "item-pvp_rate_coin-1";
    public const int DailyPlayCount = 5;
    public const int PlayCoin = 10;

    private const int AnchorNumber = 57;
    private const long AnchorStart = 1796522400000;
    private const long Period = 1468800000;
    private const int LastRecordedConfig = 58;
    private const int MinJewel = 50;
    private const int MinCoin = 100;

    private static readonly int[] LoopedConfigs = [36, 37, 38, 40, 41, 42, 43, 44, 46, 48, 50, 51, 52, 53, 54, 55, 56, 57, 58];
    private static readonly int[] RateSteps = [100, 300, 700, 1000, 1500, 2000, 2300, 2700, 3000, 3500, 4000, 4500, 5000];
    private static readonly int[] JewelRates = [1000, 2000, 3000, 4000];
    private static readonly int[] UpRates = [0, 250, 350, 430, 475, 900, 1800, 0];

    private static readonly (int Upper, int Lower, int Jewel, int Coin, int JewelStep)[] RankSteps =
    [
        (1, 1, 700, 1500, 150),
        (2, 2, 650, 1300, 150),
        (3, 9, 600, 1100, 150),
        (10, 99, 450, 900, 100),
        (100, 499, 400, 800, 100),
        (500, 999, 350, 700, 100),
        (1000, 1499, 300, 600, 100),
        (1500, 1999, 200, 500, 100),
        (2000, 0, 100, 300, 50),
    ];

    public static int Number(DateTimeOffset now) => Number(now.ToUnixTimeMilliseconds());

    public static int Number(long time) => AnchorNumber + (int)Math.Floor((time - AnchorStart) / (double)Period);

    public static long Start(int number) => AnchorStart + (number - AnchorNumber) * Period;

    public static long End(int number) => Start(number + 1);

    public static int PlaysOffered(int number, DateTimeOffset now)
    {
        var time = Math.Clamp(now.ToUnixTimeMilliseconds(), Start(number), End(number) - 1);
        return DailyPlayCount * ((Counters.Day(time) - Counters.Day(Start(number))).Days + 1);
    }

    public Master.PvpRateConfig Config(int number)
    {
        if (master.Find<Master.PvpRateConfig>(ConfigId(number)) is { } config && IsPlayable(config))
        {
            return config;
        }
        var index = LoopedConfigs[(Math.Max(number, LastRecordedConfig + 1) - LastRecordedConfig - 1) % LoopedConfigs.Length];
        return master.Get<Master.PvpRateConfig>(ConfigId(index));
    }

    private static string ConfigId(int number) => $"pvp_rate_config-{number}";

    private static bool IsPlayable(Master.PvpRateConfig config)
    {
        return config.Stages.Select(s => s.PlanType).SequenceEqual([ProducePlanType.Plan1, ProducePlanType.Plan2, ProducePlanType.Plan3]);
    }

    public static IEnumerable<PvpRateRateReward> RateRewards(PvpRateGrade grade)
    {
        foreach (var rate in RateSteps)
        {
            var reward = rate == RateSteps[^1] ? Jewel(50 * (int)grade)
                : JewelRates.Contains(rate) ? Jewel(100)
                : Coin(90 + 10 * (int)grade);
            yield return new PvpRateRateReward { Rate = rate, Reward = reward };
        }
    }

    public static IEnumerable<PvpRateRankReward> RankRewards(PvpRateGrade grade)
    {
        var step = (int)grade - (int)PvpRateGrade._3;
        foreach (var (upper, lower, jewel, coin, jewelStep) in RankSteps)
        {
            var row = new PvpRateRankReward { UpperRank = upper, LowerRank = lower };
            row.Rewards.Add(Jewel(Math.Max(MinJewel, jewel + step * jewelStep)));
            row.Rewards.Add(Coin(Math.Max(MinCoin, coin + step * 100)));
            yield return row;
        }
    }

    public static PvpRateRankReward RankReward(PvpRateGrade grade, int rank)
    {
        return RankRewards(grade).First(r => rank >= r.UpperRank && (r.LowerRank == 0 || rank <= r.LowerRank));
    }

    public static int UpRate(PvpRateGrade grade, int number, DateTimeOffset now)
    {
        return Border(UpRates[Math.Clamp((int)grade, 0, UpRates.Length - 1)], number, now);
    }

    public static int KeepRate(PvpRateGrade grade, int number, DateTimeOffset now)
    {
        return grade switch
        {
            <= PvpRateGrade._3 => 0,
            >= PvpRateGrade._7 => Border(UpRates[(int)PvpRateGrade._6] / 2, number, now),
            _ => Border(UpRates[(int)grade] / 2, number, now),
        };
    }

    public static int LossRate(int rate) => rate switch { < 2000 => 50, < 4000 => 40, < 6000 => 30, _ => 20 };

    public static int Fans(PvpRateGrade grade, bool win)
    {
        var fans = 440 + 80 * (int)grade;
        return win ? fans : fans / 2 - 4;
    }

    private static int Border(int rate, int number, DateTimeOffset now)
    {
        var progress = Math.Clamp((now.ToUnixTimeMilliseconds() - Start(number)) / (double)Period, 0, 1);
        return (int)(rate * (1 + progress / 2));
    }

    private static Reward Coin(int quantity) => new() { ResourceType = ResourceType.Item, ResourceId = CoinItemId, Quantity = quantity };

    private static Reward Jewel(int quantity) => new() { ResourceType = ResourceType.JewelTotal, Quantity = quantity };
}
