using Campus.Common.Proto.Client.Enums;

namespace Misuzu.Server.Produce;

public sealed record LayoutWeek(ProduceStepType[] Steps, int LessonPeriod = 0, int AuditionChoices = 0)
{
    public bool IsLesson => LessonPeriod > 0;
}

public static class ProduceLayouts
{
    private const ProduceStepType Business = ProduceStepType.Business;
    private const ProduceStepType Present = ProduceStepType.FanPresent;
    private const ProduceStepType Activity = ProduceStepType.EventActivity;
    private const ProduceStepType Shop = ProduceStepType.Shop;
    private const ProduceStepType Customize = ProduceStepType.Customize;
    private const ProduceStepType Refresh = ProduceStepType.Refresh;

    private static LayoutWeek Lesson(int period) => new([], period);

    private static LayoutWeek Week(params ProduceStepType[] steps) => new(steps.Append(Refresh).ToArray());

    private static LayoutWeek Refreshable(params ProduceStepType[] steps) => new([Refresh, .. steps]);

    private static LayoutWeek Audition(ProduceStepType type, int choices) => new([type], 0, choices);

    private static readonly Dictionary<string, LayoutWeek[]> Layouts = new(StringComparer.Ordinal)
    {
        ["produce-004"] =
        [
            Lesson(1), Week(Business), Week(Present, Activity), Lesson(1), Week(Business), Week(Activity, Shop), Week(Business), Refreshable(Customize),
            Audition(ProduceStepType.AuditionMid1, 3),
            Week(Present, Activity), Lesson(2), Week(Business), Week(Present, Activity, Shop), Lesson(2), Week(Business), Lesson(2), Refreshable(Customize),
            Audition(ProduceStepType.AuditionMid2, 3),
            Week(Present, Activity), Lesson(3), Week(Business), new([Present, Shop, Refresh, Customize]), Lesson(3), Week(Business), Lesson(3), new([Activity, Shop, Refresh, Customize]),
            Audition(ProduceStepType.AuditionFinal, 4),
        ],
        ["produce-005"] =
        [
            Lesson(1), Week(Business), Week(Present, Activity), Lesson(1), Week(Business), Week(Activity, Shop), Week(Business), Refreshable(Customize),
            Audition(ProduceStepType.AuditionMid1, 3),
            Week(Present, Activity), Lesson(2), Week(Business), Week(Present, Activity, Shop), Lesson(2), Week(Business), Refreshable(Customize),
            Audition(ProduceStepType.AuditionMid2, 3),
            Week(Present, Activity), Lesson(3), Week(Business), new([Present, Shop, Refresh, Customize]), Lesson(3), Week(Business), Lesson(3), new([Activity, Shop, Refresh, Customize]),
            Audition(ProduceStepType.AuditionFinal, 4),
        ],
    };

    private static readonly Dictionary<string, string> SharedContent = new(StringComparer.Ordinal)
    {
        ["produce-005"] = "produce-004",
    };

    public static LayoutWeek[]? For(string produceId)
    {
        return Layouts.GetValueOrDefault(produceId);
    }

    public static string SharedContentId(string produceId)
    {
        return SharedContent.GetValueOrDefault(produceId, produceId).Replace('-', '_');
    }

    public static int SelfLessonProducePoint(int progressLevel) => 15 + 5 * Math.Max(1, progressLevel);

    public static string SelfLessonId(string produceId, int period, bool sp)
    {
        return $"self_lesson-{SharedContentId(produceId)}-{period:00}-{(sp ? "sp" : "normal")}";
    }
}
