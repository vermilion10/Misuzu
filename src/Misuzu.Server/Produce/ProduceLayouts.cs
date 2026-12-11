using Campus.Common.Proto.Client.Enums;

namespace Misuzu.Server.Produce;

public sealed record LayoutWeek(ProduceStepType[] Steps, int LessonPeriod = 0, int AuditionChoices = 0, int LegendLesson = 0, int OpenLesson = 0, bool OpenLessonStar = false)
{
    public bool IsOpenLesson => OpenLesson > 0;

    public bool IsLesson => LessonPeriod > 0;

    public bool IsLegendLesson => LegendLesson > 0;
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

    private static LayoutWeek LegendLesson(int number) => new([], 0, 0, number);

    private static LayoutWeek Steps(params ProduceStepType[] steps) => new(steps);

    private static LayoutWeek OpenLesson(int period, bool star) => new([], 0, 0, 0, period, star);

    private const ProduceStepType SchoolVocal = ProduceStepType.EventSchoolVocal;
    private const ProduceStepType SchoolDance = ProduceStepType.EventSchoolDance;
    private const ProduceStepType SchoolVisual = ProduceStepType.EventSchoolVisual;
    private const ProduceStepType School = ProduceStepType.EventSchool;
    private const ProduceStepType Gift = ProduceStepType.Present;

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

    private static readonly Dictionary<string, LayoutWeek[]> FirstStarLayouts = new(StringComparer.Ordinal)
    {
        ["produce-006"] =
        [
            Steps(School), Steps(School), Steps(Gift, Activity), LegendLesson(1), Steps(Gift, Activity, Shop, Refresh), Steps(School), LegendLesson(2), Steps(Shop, Refresh), Steps(Customize),
            Audition(ProduceStepType.AuditionMid1, 1),
            Steps(Gift, Activity, Refresh), LegendLesson(3), Steps(Gift, Activity, Shop, Refresh), LegendLesson(4), Steps(School, Refresh), LegendLesson(5), Steps(Shop, Refresh, Customize),
            Audition(ProduceStepType.AuditionFinal, 1),
        ],
    };

    private static readonly Dictionary<string, LayoutWeek[]> HifLayouts = new(StringComparer.Ordinal)
    {
        ["produce-007"] =
        [
            Steps(Present, Shop, Refresh, Customize), OpenLesson(1, true), Steps(SchoolVocal, SchoolDance, SchoolVisual, Refresh), OpenLesson(1, false), Steps(Activity, Shop, Refresh), Steps(SchoolVocal, SchoolDance, SchoolVisual, Refresh),
            Audition(ProduceStepType.AuditionMid1, 1),
            Steps(Present, Activity, Refresh), OpenLesson(2, true), Steps(SchoolVocal, SchoolDance, SchoolVisual, Refresh), OpenLesson(2, false), Steps(Shop, Refresh, Customize),
            Audition(ProduceStepType.AuditionMid2, 1),
            Steps(Present, Activity, Refresh), OpenLesson(3, true), Steps(Present, Activity, Shop, Refresh), Steps(SchoolVocal, SchoolDance, SchoolVisual, Refresh), OpenLesson(3, false), Steps(Shop, Refresh, Customize),
            Audition(ProduceStepType.AuditionFinal, 1),
        ],
        ["produce-008"] =
        [
            Steps(SchoolVocal, SchoolDance, SchoolVisual, Refresh), OpenLesson(4, true), Steps(Present, Activity, Refresh), Steps(SchoolVocal, SchoolDance, SchoolVisual, Refresh), OpenLesson(4, false), Steps(Shop, Refresh),
            Audition(ProduceStepType.AuditionMid1, 1),
            Steps(ProduceStepType.Interval),
            Audition(ProduceStepType.AuditionFinal, 1),
        ],
    };

    private static readonly Dictionary<string, string> SharedContent = new(StringComparer.Ordinal)
    {
        ["produce-005"] = "produce-004",
    };

    public static LayoutWeek[]? For(string produceId)
    {
        return Layouts.GetValueOrDefault(produceId) ?? FirstStarLayouts.GetValueOrDefault(produceId) ?? HifLayouts.GetValueOrDefault(produceId);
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
