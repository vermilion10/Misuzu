using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class Hif
{
    public const string GroupId = "produce_group-003";
    public const int PresentProducePoint = 80;

    private static readonly Dictionary<string, (Dictionary<int, int> IdolCard, Dictionary<int, string> AfterStep)> MidRunStories = new(StringComparer.Ordinal)
    {
        ["produce-007"] = (new() { [2] = 1, [11] = 2 }, new() { [6] = "mid1", [12] = "mid2", [19] = "final" }),
        ["produce-008"] = (new(), new() { [6] = "mid1" }),
    };

    public static bool Is(ProduceRun run) => run.Progress.ProduceGroupId == GroupId;

    public static bool IsFinal(ProduceRun run) => Is(run) && run.Master.Find<Master.Produce>(run.Progress.ProduceId)?.ProduceSplitType == ProduceSplitType.Final;

    public static int AuditionNumber(ProduceRun run)
    {
        var layout = ProduceLayouts.For(run.Progress.ProduceId);
        if (layout is null)
        {
            return 1;
        }
        return layout.Take(Math.Max(0, run.Progress.StepNumber - 1)).Count(w => w.AuditionChoices > 0) + 1;
    }

    private static string Ordinal(int number) => number switch
    {
        1 => "1st",
        2 => "2nd",
        _ => "3rd",
    };

    public static string PresentId(ProduceRun run) => $"present_result-{ProduceLayouts.SharedContentId(run.Progress.ProduceId)}-{AuditionNumber(run)}";

    public static string ShopId(ProduceRun run) => IsFinal(run)
        ? $"shop-{ProduceLayouts.SharedContentId(run.Progress.ProduceId)}"
        : $"shop-{ProduceLayouts.SharedContentId(run.Progress.ProduceId)}-before_{Ordinal(Math.Clamp(AuditionNumber(run), 2, 3))}";

    public static string? SchoolEvent(ProduceRun run, ProduceStepType type)
    {
        var parameter = type switch
        {
            ProduceStepType.EventSchoolVocal => "vocal",
            ProduceStepType.EventSchoolDance => "dance",
            _ => "visual",
        };
        return Pick(run, $"event-detail-school-{parameter}-003-{ProduceLayouts.SharedContentId(run.Progress.ProduceId)}-{Business.PlanToken(run)}-");
    }

    public static string? ActivityEvent(ProduceRun run) => Pick(run, $"event-detail-activity-003-{ProduceLayouts.SharedContentId(run.Progress.ProduceId)}-");

    private static string? Pick(ProduceRun run, string prefix)
    {
        var pool = run.Master.All<Master.ProduceStepEventDetail>().Select(d => d.Id).Where(id => id.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        var labels = pool.Select(id => System.Text.RegularExpressions.Regex.Match(id[prefix.Length..], @"^before_(\d)")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).Distinct().Order().ToList();
        if (labels.Count > 0)
        {
            var number = AuditionNumber(run);
            var label = labels.Where(l => l >= number).DefaultIfEmpty(labels[^1]).First();
            pool = pool.Where(id => id[prefix.Length..].StartsWith($"before_{Ordinal(label)}-", StringComparison.Ordinal)).ToList();
        }
        if (pool.Count == 0)
        {
            return null;
        }
        var used = run.Transaction.All<UserProduceProgressEvent>().Select(e => e.ProduceStepEventDetailId).ToHashSet(StringComparer.Ordinal);
        var fresh = pool.Where(id => !used.Contains(id)).ToList();
        var from = fresh.Count > 0 ? fresh : pool;
        return from[run.Random.Next(from.Count)];
    }

    public static string? StoryEvent(ProduceRun run, string kind)
    {
        var prefix = $"event-detail-p_story-003-{run.Progress.ProduceId}-{kind}-";
        var pool = run.Master.All<Master.ProduceStepEventDetail>().Select(d => d.Id).Where(id => id.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(id => id, StringComparer.Ordinal).ToList();
        return pool.Count == 0 ? null : pool[run.Random.Next(pool.Count)];
    }

    public static string? CharacterEvent(ProduceRun run, string kind)
    {
        if (kind == "after-audition-final-failure")
        {
            return null;
        }
        if (kind.Contains("failure", StringComparison.Ordinal))
        {
            return StoryEvent(run, "failure");
        }
        return kind switch
        {
            "opening" => StoryEvent(run, "opening"),
            "ending-normal" or "ending-true" => StoryEvent(run, "ending-a"),
            "after-audition-final-normal" => StoryEvent(run, "after_audition_final"),
            _ => null,
        };
    }

    public static string? AfterAuditionStory(ProduceRun run, ProduceStepType type) => type switch
    {
        ProduceStepType.AuditionMid1 => StoryEvent(run, "after_audition_mid1"),
        ProduceStepType.AuditionMid2 => StoryEvent(run, "after_audition_mid2"),
        _ => StoryEvent(run, "after_audition_final"),
    };

    public static bool BeginAfterStepStory(ProduceRun run)
    {
        var p = run.Progress;
        if (!Is(run) || !MidRunStories.TryGetValue(p.ProduceId, out var stories))
        {
            return false;
        }
        var played = run.Transaction.All<UserProduceProgressEvent>().Select(e => e.ProduceStepEventDetailId).ToHashSet(StringComparer.Ordinal);
        if (stories.IdolCard.TryGetValue(p.StepNumber, out var idolNumber))
        {
            var id = $"event-detail-p_story-{p.IdolCardId}-{idolNumber:00}";
            if (!played.Contains(id) && run.Master.Find<Master.ProduceStepEventDetail>(id) is not null)
            {
                EventEngine.Begin(run, id, ProduceProgressStatus.AfterStepIdolCardEvent);
                return true;
            }
        }
        if (stories.AfterStep.TryGetValue(p.StepNumber, out var audition)
            && !played.Any(e => e.Contains($"-after_step_before_audition_{audition}-", StringComparison.Ordinal))
            && StoryEvent(run, $"after_step_before_audition_{audition}") is { } story)
        {
            EventEngine.Begin(run, story, ProduceProgressStatus.AfterStepCharacterEvent);
            return true;
        }
        return false;
    }
}
