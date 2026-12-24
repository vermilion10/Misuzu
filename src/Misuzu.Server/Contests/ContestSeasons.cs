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

    private static readonly int[] LoopedConfigs = [36, 37, 38, 40, 41, 42, 43, 44, 46, 48, 50, 51, 52, 53, 54, 55, 56, 57, 58];
    private static readonly int[] RateSteps = [100, 300, 700, 1000, 1500, 2000, 2300, 2700, 3000, 3500, 4000, 4500, 5000];
    private static readonly int[] JewelRates = [1000, 2000, 3000, 4000];
    private static readonly int[] TopRateJewels = [100, 100, 150, 150, 200, 200, 250, 300];

    private static readonly (int Upper, int Lower, int Jewel, int Coin)[][] RankTables =
    [
        [(1, 1, 500, 1300), (2, 2, 450, 1100), (3, 9, 400, 900), (10, 99, 250, 700), (100, 499, 200, 600), (500, 999, 150, 500), (1000, 1999, 100, 400), (2000, 0, 50, 300)],
        [(1, 1, 600, 1400), (2, 2, 550, 1200), (3, 9, 500, 1000), (10, 99, 350, 800), (100, 499, 300, 700), (500, 999, 250, 600), (1000, 1499, 200, 500), (1500, 1999, 150, 400), (2000, 0, 50, 300)],
        [(1, 1, 700, 1500), (2, 2, 650, 1300), (3, 9, 600, 1100), (10, 99, 450, 900), (100, 499, 400, 800), (500, 999, 350, 700), (1000, 1499, 300, 600), (1500, 1999, 200, 500), (2000, 0, 100, 300)],
        [(1, 1, 850, 1600), (2, 2, 800, 1400), (3, 9, 750, 1200), (10, 99, 550, 1000), (100, 499, 500, 900), (500, 999, 450, 800), (1000, 1499, 400, 700), (1500, 1999, 300, 600), (2000, 0, 150, 400)],
        [(1, 1, 1000, 1700), (2, 2, 900, 1500), (3, 9, 850, 1300), (10, 99, 650, 1100), (100, 499, 600, 1000), (500, 999, 550, 900), (1000, 1499, 500, 800), (1500, 1999, 400, 700), (2000, 0, 200, 400)],
        [(1, 1, 1200, 1800), (2, 2, 1100, 1600), (3, 9, 1000, 1400), (10, 49, 800, 1200), (50, 99, 750, 1100), (100, 249, 700, 1050), (250, 499, 650, 1000), (500, 999, 600, 950), (1000, 1499, 550, 900), (1500, 1999, 500, 800), (2000, 0, 300, 500)],
        [(1, 1, 1400, 2000), (2, 2, 1300, 1800), (3, 9, 1200, 1600), (10, 49, 1000, 1400), (50, 99, 900, 1300), (100, 249, 800, 1200), (250, 499, 750, 1100), (500, 999, 700, 1050), (1000, 1499, 650, 1000), (1500, 1999, 600, 900), (2000, 0, 400, 500)],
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
            var reward = rate == RateSteps[^1] ? Jewel(TopRateJewels[Math.Clamp((int)grade, 0, TopRateJewels.Length - 1)])
                : JewelRates.Contains(rate) ? Jewel(100)
                : Coin(90 + 10 * (int)grade);
            yield return new PvpRateRateReward { Rate = rate, Reward = reward };
        }
    }

    public static IEnumerable<PvpRateRankReward> RankRewards(PvpRateGrade grade)
    {
        foreach (var (upper, lower, jewel, coin) in RankTables[Math.Clamp((int)grade, 1, RankTables.Length) - 1])
        {
            var row = new PvpRateRankReward { UpperRank = upper, LowerRank = lower };
            row.Rewards.Add(Jewel(jewel));
            row.Rewards.Add(Coin(coin));
            yield return row;
        }
    }

    public static PvpRateRankReward RankReward(PvpRateGrade grade, int rank)
    {
        return RankRewards(grade).First(r => rank >= r.UpperRank && (r.LowerRank == 0 || rank <= r.LowerRank));
    }

    public static int LossRate(int rate) => rate switch { < 2000 => 50, < 4000 => 40, < 6000 => 30, _ => 20 };

    public static int Fans(PvpRateGrade grade, bool win)
    {
        var fans = 440 + 80 * (int)grade;
        return win ? fans : fans / 2 - 4;
    }

    private static Reward Coin(int quantity) => new() { ResourceType = ResourceType.Item, ResourceId = CoinItemId, Quantity = quantity };

    private static Reward Jewel(int quantity) => new() { ResourceType = ResourceType.JewelTotal, Quantity = quantity };
}
