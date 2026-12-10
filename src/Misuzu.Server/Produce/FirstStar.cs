using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class FirstStar
{
    public const string GroupId = "produce_group-001";
    public const int PresentProducePoint = 180;

    private static readonly string[] Phases = ["early", "middle", "final"];

    public static bool Is(ProduceRun run) => run.Progress.ProduceGroupId == GroupId;

    public static string Phase(ProduceRun run)
    {
        var layout = ProduceLayouts.For(run.Progress.ProduceId);
        var mid = layout is null ? 0 : Array.FindIndex(layout, w => w.AuditionChoices > 0) + 1;
        var step = run.Progress.StepNumber;
        if (mid <= 0 || step > mid)
        {
            return "final";
        }
        return step <= mid / 2 ? "early" : "middle";
    }

    public static string PresentId(ProduceRun run)
    {
        return $"present_result-{ProduceLayouts.SharedContentId(run.Progress.ProduceId)}-{LegendLessons.Family(run)}-{Phase(run)}";
    }

    public static string ShopId(ProduceRun run)
    {
        var visited = run.Transaction.All<UserProduceProgressSchedule>().Count(s => s.StepNumber < run.Progress.StepNumber && s.SelectedStepType == ProduceStepType.Shop);
        return $"shop-{ProduceLayouts.SharedContentId(run.Progress.ProduceId)}-{LegendLessons.Family(run)}-{Phases[Math.Min(visited, Phases.Length - 1)]}";
    }

    public static string? StepEvent(ProduceRun run, string kind)
    {
        var group = run.Progress.ProduceGroupId.Replace("produce_group-", "");
        var prefix = $"event-detail-{kind}-{group}-{ProduceLayouts.SharedContentId(run.Progress.ProduceId)}-{Business.PlanToken(run)}-{Phase(run)}-";
        var used = run.Transaction.All<UserProduceProgressEvent>().Select(e => e.ProduceStepEventDetailId).ToHashSet(StringComparer.Ordinal);
        var pool = run.Master.All<Master.ProduceStepEventDetail>().Select(d => d.Id).Where(id => id.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        if (pool.Count == 0)
        {
            return null;
        }
        var fresh = pool.Where(id => !used.Contains(id)).ToList();
        var from = fresh.Count > 0 ? fresh : pool;
        return from[run.Random.Next(from.Count)];
    }

    private static readonly Dictionary<string, (Dictionary<int, int> IdolCard, Dictionary<int, int> AfterStep)> MidRunStories = new(StringComparer.Ordinal)
    {
        ["produce-006"] = (new() { [2] = 1, [11] = 2 }, new() { [3] = 1, [12] = 2 }),
    };

    public static string? StoryEvent(ProduceRun run, string kind)
    {
        var ids = run.Master.All<Master.ProduceStepEventDetail>().Select(d => d.Id).ToList();
        foreach (var group in new[] { "001", "002" })
        {
            var exact = $"event-detail-{group}-p_story-001-{kind}";
            if (ids.Contains(exact))
            {
                return exact;
            }
        }
        var trimmed = System.Text.RegularExpressions.Regex.Replace(kind, @"-\d{2}$", "");
        var variants = ids.Where(id => id.StartsWith($"event-detail-001-p_story-001-{trimmed}-", StringComparison.Ordinal) || id.StartsWith($"event-detail-002-p_story-001-{trimmed}-", StringComparison.Ordinal))
            .Where(id => System.Text.RegularExpressions.Regex.IsMatch(id[(id.IndexOf(trimmed, StringComparison.Ordinal) + trimmed.Length)..], @"^(-normal)?-\d{2}$"))
            .OrderBy(id => id, StringComparer.Ordinal).ToList();
        return variants.Count == 0 ? null : variants[run.Random.Next(variants.Count)];
    }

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
        if (stories.AfterStep.TryGetValue(p.StepNumber, out var stepNumber)
            && !played.Any(e => e.Contains($"p_story-001-after-step-{stepNumber}-", StringComparison.Ordinal))
            && StoryEvent(run, $"after-step-{stepNumber}-normal") is { } story)
        {
            EventEngine.Begin(run, story, ProduceProgressStatus.AfterStepCharacterEvent);
            return true;
        }
        return false;
    }

    public static string? OpeningEvent(ProduceRun run)
    {
        var p = run.Progress;
        var group = p.ProduceGroupId.Replace("produce_group-", "");
        var produceGroup = run.Master.All<Master.ProduceGroup>().FirstOrDefault(g => g.Id == p.ProduceGroupId);
        var trueEnd = produceGroup is not null && p.TrueEndProduceTypes.Contains(produceGroup.Type);
        var prefix = $"event-detail-{group}-p_story-{group}-opening-{(trueEnd ? "true" : "normal")}-";
        var candidates = run.Master.All<Master.ProduceStepEventDetail>().Select(d => d.Id).Where(id => id.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(id => id, StringComparer.Ordinal).ToList();
        if (candidates.Count == 0)
        {
            return null;
        }
        var rank = produceGroup is null ? 0 : produceGroup.ProduceIds.IndexOf(p.ProduceId);
        return candidates[Math.Clamp(rank, 0, candidates.Count - 1)];
    }
}
