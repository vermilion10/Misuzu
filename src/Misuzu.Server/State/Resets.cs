using Campus.Common.Proto.Client.Enums;

namespace Misuzu.Server.State;

public static class Resets
{
    private static readonly TimeSpan HourJapan = TimeSpan.FromHours(5);
    private static readonly TimeSpan Japan = TimeSpan.FromHours(9);

    public static bool Repeats(ResetTimingType timing) => timing is ResetTimingType.Daily or ResetTimingType.Weekly or ResetTimingType.Monthly;

    public static string Period(ResetTimingType timing, DateTimeOffset now)
    {
        var day = Counters.Day(now);
        return timing switch
        {
            ResetTimingType.Daily => day.ToString("yyyyMMdd"),
            ResetTimingType.Weekly => day.AddDays(-(((int)day.DayOfWeek + 6) % 7)).ToString("yyyyMMdd"),
            ResetTimingType.Monthly => day.ToString("yyyyMM"),
            _ => "always",
        };
    }

    public static long Next(ResetTimingType timing, DateTimeOffset now)
    {
        var day = Counters.Day(now);
        var next = timing switch
        {
            ResetTimingType.Weekly => day.AddDays(7 - (((int)day.DayOfWeek + 6) % 7)),
            ResetTimingType.Monthly => new DateTime(day.Year, day.Month, 1).AddMonths(1),
            _ => day.AddDays(1),
        };
        return new DateTimeOffset(next.Add(HourJapan), Japan).ToUnixTimeMilliseconds();
    }
}
