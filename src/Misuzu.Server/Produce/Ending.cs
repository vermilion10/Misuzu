using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class Ending
{
    public static void StartLiveEvaluation(ProduceRun run)
    {
        var p = run.Progress;
        if (p.Status != ProduceProgressStatus.StartBeforeLiveEvaluation)
        {
            throw GameErrorException.Invalid($"live evaluation while {p.Status}");
        }
        p.LiveType = LiveType(run);
        p.ProduceScore = MemoryRoll.Score(run);
        p.Status = ProduceProgressStatus.EndBeforeLiveEvaluation;
    }

    public static void EndLiveEvaluation(ProduceRun run)
    {
        var p = run.Progress;
        if (p.Status != ProduceProgressStatus.EndBeforeLiveEvaluation)
        {
            throw GameErrorException.Invalid($"live evaluation end while {p.Status}");
        }
        if (p.IsFailedProduce)
        {
            BeginOrEnd(run, EventEngine.CharacterEvent(run, "after-audition-final-failure"), ProduceProgressStatus.CharacterEventEnding);
            return;
        }
        if (!FirstStar.Is(run) && !Hif.IsFinal(run) && IdolCardEvent(run) is { } story)
        {
            EventEngine.Begin(run, story, ProduceProgressStatus.IdolCardEvent);
            return;
        }
        var ending = FirstStar.Is(run) && p.LiveType == ProduceLiveType.TrueEnd ? EventEngine.CharacterEvent(run, "ending-true") ?? NormalEnding(run) : NormalEnding(run);
        BeginOrEnd(run, ending, ProduceProgressStatus.CharacterEventEnding);
    }

    public static void AfterEvent(ProduceRun run, ProduceProgressStatus resolved)
    {
        var p = run.Progress;
        switch (resolved)
        {
            case ProduceProgressStatus.IdolCardEvent:
                p.Status = ProduceProgressStatus.CharacterEventEnding;
                var added = Bonds.Evaluate(run, ResultGrade.Unknown, false);
                var trueEndLevel = TrueEndDearnessLevel(run);
                if (trueEndLevel > 0 && added.Contains(trueEndLevel))
                {
                    var trueEndGroup = run.Master.All<Master.ProduceGroup>().First(g => g.Id == p.ProduceGroupId);
                    State.Progression.RecordTrueEnd(run.Transaction, p.CharacterId, trueEndGroup.Type);
                    p.DearnessStoryDearnessLevel = trueEndLevel;
                }
                else if (p.LiveType == ProduceLiveType.TrueEnd)
                {
                    var level = State.Progression.BondLevel(run.Transaction, p.CharacterId) >= trueEndLevel ? trueEndLevel : 0;
                    if (level > 0)
                    {
                        p.DearnessStoryDearnessLevel = level;
                    }
                    else
                    {
                        p.Status = ProduceProgressStatus.End;
                    }
                }
                else if (NormalEnding(run) is { } ending)
                {
                    EventEngine.Begin(run, ending, ProduceProgressStatus.CharacterEventEnding);
                }
                else
                {
                    p.Status = ProduceProgressStatus.End;
                }
                break;
            case ProduceProgressStatus.CharacterEventEnding:
                p.Status = ProduceProgressStatus.End;
                break;
            case ProduceProgressStatus.CharacterEventFailure:
                p.IsFailedProduce = true;
                p.Status = ProduceProgressStatus.StartBeforeLiveEvaluation;
                break;
        }
    }

    private static int TrueEndDearnessLevel(ProduceRun run)
    {
        var p = run.Progress;
        var group = run.Master.All<Master.ProduceGroup>().FirstOrDefault(g => g.Id == p.ProduceGroupId);
        if (group is null)
        {
            return 0;
        }
        return run.Master.All<Master.CharacterDearnessLevel>()
            .Where(d => d.CharacterId == p.CharacterId && d.TrueEndAchievementProduceType == group.Type)
            .Select(d => d.DearnessLevel).DefaultIfEmpty(0).Min();
    }

    public static void ReadDearnessStory(ProduceRun run)
    {
        var p = run.Progress;
        p.DearnessStoryDearnessLevel = 0;
        if (p.Status == ProduceProgressStatus.CharacterEventEnding && p.EffectStepId.Length == 0)
        {
            p.Status = ProduceProgressStatus.End;
        }
    }

    private static void BeginOrEnd(ProduceRun run, string? story, ProduceProgressStatus status)
    {
        if (story is null)
        {
            run.Progress.Status = ProduceProgressStatus.End;
            return;
        }
        EventEngine.Begin(run, story, status);
    }

    private static ProduceLiveType LiveType(ProduceRun run)
    {
        var p = run.Progress;
        if (p.IsFailedProduce)
        {
            return ProduceLiveType.E;
        }
        var final = p.Auditions.LastOrDefault(a => a.AuditionStepType == ProduceStepType.AuditionFinal);
        if (final is null)
        {
            return ProduceLiveType.E;
        }
        var allowed = run.Master.All<Master.ProduceLiveEvaluation>().Where(l => l.ProduceId == p.ProduceId && l.CharacterId == p.CharacterId).Select(l => l.LiveType).ToHashSet();
        var max = run.Master.All<Master.ProduceStepAuditionDifficulty>().Where(d => d.ProduceId == p.ProduceId && d.StepType == ProduceStepType.AuditionFinal).Select(d => d.Number).DefaultIfEmpty(1).Max();
        var type = final.Rank switch
        {
            1 when final.SelectNumber >= max => ProduceLiveType.TrueEnd,
            1 => ProduceLiveType.A,
            2 => ProduceLiveType.B,
            3 => ProduceLiveType.C,
            _ => ProduceLiveType.D,
        };
        if (allowed.Count > 0 && !allowed.Contains(type))
        {
            type = new[] { ProduceLiveType.A, ProduceLiveType.B, ProduceLiveType.C, ProduceLiveType.D, ProduceLiveType.E }.FirstOrDefault(allowed.Contains, ProduceLiveType.A);
        }
        return type;
    }

    private static string? IdolCardEvent(ProduceRun run)
    {
        var id = $"event-detail-p_story-{run.Progress.IdolCardId}-03";
        return run.Master.Find<Master.ProduceStepEventDetail>(id) is null ? null : id;
    }

    private static string? NormalEnding(ProduceRun run)
    {
        return EventEngine.CharacterEvent(run, "ending-normal") ?? EventEngine.CharacterEvent(run, "after-audition-final-normal");
    }
}
