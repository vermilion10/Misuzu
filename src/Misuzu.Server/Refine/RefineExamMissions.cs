using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Refine;

public static class RefineExamMissions
{
    private const string IconPrefix = "img_general_ui_refine_ingame-mission_";
    private const int NoStaminaTrigger = 52;
    private const int TierCount = 6;

    public static void Create(RefineRun run, bool isLesson)
    {
        run.DeleteRows<UserRefineProgressExamMission>();
        if (run.IsLastSection)
        {
            return;
        }
        var section = run.Progress.SectionNumber;
        var tier = section <= 2 ? section - 1 : Math.Min(TierCount - 1, (section + 1) / 2);
        var numbers = isLesson && section == 1 ? FirstLesson(run) : Roll(run, isLesson, section, tier);
        for (var i = 0; i < numbers.Count; i++)
        {
            var triggerId = $"e_trigger-{run.Key}-exam_mission-{numbers[i]:000}";
            if (run.Master.Find<Master.ProduceExamTrigger>(triggerId) is null)
            {
                continue;
            }
            var (icon, color) = Style(numbers[i]);
            run.Transaction.Put(new UserRefineProgressExamMission
            {
                Number = i + 1,
                IconAssetId = IconPrefix + icon,
                BackgroundColor = color,
                ProduceExamTriggerId = triggerId,
                ThresholdTriggerCount = 1,
                ResourceType = ProduceResourceType.RewardReroll,
                Quantity = i == 2 ? 2 : 1,
            });
        }
    }

    public static void Report(RefineRun run, IEnumerable<(int Number, int Count)> results)
    {
        foreach (var (number, count) in results)
        {
            var row = run.Transaction.Find<UserRefineProgressExamMission>(number);
            if (row is null || count < 0)
            {
                throw GameErrorException.Invalid($"refine exam mission {number} x{count}");
            }
            row.ResultTriggerCount = count;
            run.Transaction.Put(row);
        }
    }

    public static void ClearCounts(RefineRun run)
    {
        foreach (var row in run.Transaction.All<UserRefineProgressExamMission>())
        {
            row.ResultTriggerCount = 0;
            run.Transaction.Put(row);
        }
    }

    public static List<int> Achieved(RefineRun run, IReadOnlyList<int> numbers)
    {
        var quantities = new List<int>();
        foreach (var number in numbers.Distinct())
        {
            var row = run.Transaction.Find<UserRefineProgressExamMission>(number);
            if (row is null || row.ResultTriggerCount < row.ThresholdTriggerCount)
            {
                throw GameErrorException.Invalid($"refine exam mission {number} is not achieved");
            }
            quantities.Add(row.Quantity);
        }
        run.Track(MissionType.IncrementRefineExamMissionClearCount, quantities.Count);
        return quantities;
    }

    private static List<int> FirstLesson(RefineRun run) => run.Random.Next(2) == 0 ? [28, 79, 54] : [79, 28, 54];

    private static List<int> Roll(RefineRun run, bool isLesson, int section, int tier)
    {
        var early = new List<int> { 29 + tier, (isLesson ? 55 : 67) + tier, 41 + tier, 80 + tier, NoStaminaTrigger };
        var late = new List<int> { 35 + tier, (isLesson ? 61 : 73) + tier, 86 + tier };
        if (!isLesson)
        {
            early.AddRange([section, 9 + section, 18 + section]);
        }
        if (tier >= 1)
        {
            late.Add(46 + tier);
        }
        if (tier >= 2)
        {
            early.Add(90 + tier);
            late.Add(94 + tier);
        }
        var first = run.Pick(early);
        early.Remove(first);
        return [first, run.Pick(early), run.Pick(late)];
    }

    private static (string Icon, string Color) Style(int number) => number switch
    {
        <= 9 => ("vocal", "F23584"),
        <= 18 => ("dance", "1A85ED"),
        <= 27 => ("visual", "FEB12F"),
        >= 41 and <= 51 => ("enchant", "F4AB37"),
        NoStaminaTrigger => ("hurt", "3FDF00"),
        >= 79 and <= 91 => ("examlessonbuff", "0FB5FF"),
        _ => ("skillcard", "F4AB37"),
    };
}
