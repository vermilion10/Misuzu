using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class EventEngine
{
    public static void Begin(ProduceRun run, string detailId, ProduceProgressStatus status, ProduceStepType effectStepType = ProduceStepType.Event)
    {
        run.Progress.Status = status;
        run.Progress.EffectStepType = effectStepType;
        run.Progress.EffectStepId = detailId;
    }

    public static bool HasPendingEvent(ProduceRun run) => run.Progress.EffectStepId.Length > 0;

    public static bool Resolve(ProduceRun run, int suggestionIndex, ILogger? logger)
    {
        var p = run.Progress;
        var detailId = p.EffectStepId;
        if (detailId.Length == 0)
        {
            throw GameErrorException.Invalid("no event is waiting");
        }
        var detail = run.Master.Find<Master.ProduceStepEventDetail>(detailId);
        var success = true;
        var origin = new ProduceTriggerOrigin { OriginType = ProduceTriggerOriginType.Event, OriginOwnerId = detailId };
        var effectStepType = p.EffectStepType;
        long recordedIndex = 0;
        if (detail is not null)
        {
            ApplyEffects(run, RushRun.ItemEffect(run) is { } rushItems ? detail.ProduceEffectIds.Append(rushItems) : detail.ProduceEffectIds, origin, logger);
            if (detail.ProduceStepEventSuggestionIds.Count > 0)
            {
                var index = Math.Clamp(suggestionIndex, 0, detail.ProduceStepEventSuggestionIds.Count - 1);
                recordedIndex = index;
                var suggestion = run.Master.Find<Master.ProduceStepEventSuggestion>(detail.ProduceStepEventSuggestionIds[index]);
                if (suggestion is not null)
                {
                    var suggestionOrigin = new ProduceTriggerOrigin { OriginType = ProduceTriggerOriginType.Event, OriginOwnerId = detailId, OriginId = suggestion.Id };
                    if (suggestion.ProducePoint > 0) p.ProducePoint = Math.Max(0, p.ProducePoint - suggestion.ProducePoint);
                    if (suggestion.Stamina > 0) run.ChangeStamina(-suggestion.Stamina);
                    success = suggestion.AlwaysSuccessful || suggestion.SuccessProbabilityPermyriad == 0 || run.Random.Next(10000) < suggestion.SuccessProbabilityPermyriad;
                    ApplyEffects(run, suggestion.ProduceEffectIds.Concat(success ? suggestion.SuccessProduceEffectIds : suggestion.FailProduceEffectIds), suggestionOrigin, logger);
                }
            }
        }
        var events = run.Transaction.All<UserProduceProgressEvent>();
        run.Transaction.Put(new UserProduceProgressEvent
        {
            ProduceStepEventDetailId = detailId,
            Number = events.Count == 0 ? 1 : events.Max(e => e.Number) + 1,
            SuggestionIndex = recordedIndex,
            Success = success,
        });
        p.EffectStepType = ProduceStepType.Unknown;
        p.EffectStepId = "";
        p.OriginStepType = ProduceStepType.Unknown;
        var phase = effectStepType switch
        {
            ProduceStepType.EventBusiness => ProducePhaseType.EndStepEventBusiness,
            ProduceStepType.EventActivity => ProducePhaseType.EndStepEventActivity,
            ProduceStepType.EventSchool or ProduceStepType.EventSchoolVocal or ProduceStepType.EventSchoolDance or ProduceStepType.EventSchoolVisual => ProducePhaseType.EndStepEventSchool,
            _ => ProducePhaseType.Unknown,
        };
        if (phase != ProducePhaseType.Unknown)
        {
            SkillEngine.Fire(run, new TriggerContext(phase), logger);
            if (phase == ProducePhaseType.EndStepEventBusiness)
            {
                SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.EndStepEventSchool), logger);
            }
        }
        return success;
    }

    public static void ApplyEffects(ProduceRun run, IEnumerable<string> effectIds, ProduceTriggerOrigin origin, ILogger? logger)
    {
        run.BeginGroup();
        try
        {
            ApplyEach(run, effectIds, origin, logger);
        }
        finally
        {
            run.EndGroup();
        }
    }

    private static void ApplyEach(ProduceRun run, IEnumerable<string> effectIds, ProduceTriggerOrigin origin, ILogger? logger)
    {
        foreach (var id in effectIds)
        {
            var effect = run.Master.Find<Master.ProduceEffect>(id);
            if (effect is null)
            {
                logger?.LogWarning("Produce effect {Effect} is not in the master data", id);
                continue;
            }
            Effects.Apply(run, effect, origin, null, logger);
        }
    }

    public static string? OpeningEvent(ProduceRun run)
    {
        if (FirstStar.Is(run))
        {
            return FirstStar.OpeningEvent(run);
        }
        if (Hif.Is(run))
        {
            return Hif.StoryEvent(run, "opening");
        }
        return CharacterEvent(run, "opening");
    }

    public static string? CharacterEvent(ProduceRun run, string kind)
    {
        if (FirstStar.Is(run))
        {
            return FirstStar.StoryEvent(run, kind);
        }
        if (Hif.Is(run))
        {
            return Hif.CharacterEvent(run, kind);
        }
        var group = run.Progress.ProduceGroupId.Replace("produce_group-", "");
        var prefix = $"event-detail-{group}-p_story_{group}_{run.Progress.CharacterId}_{kind}";
        var produceSuffix = "-" + run.Progress.ProduceId.Replace('-', '_');
        var candidates = run.Master.All<Master.ProduceStepEventDetail>().Where(d => d.Id.StartsWith(prefix, StringComparison.Ordinal)).Select(d => d.Id).ToList();
        return candidates.FirstOrDefault(id => id.EndsWith(produceSuffix, StringComparison.Ordinal))
            ?? candidates.Where(id => !id.Contains("-produce_", StringComparison.Ordinal)).OrderBy(id => id, StringComparer.Ordinal).FirstOrDefault();
    }

    public static string? NextSupportCardEvent(ProduceRun run, bool force)
    {
        var used = run.Transaction.All<UserProduceProgressEvent>().Select(e => e.ProduceStepEventDetailId).ToHashSet(StringComparer.Ordinal);
        var remaining = new List<string>();
        foreach (var card in run.SupportCards)
        {
            var next = run.Master.All<Master.ProduceEventSupportCard>()
                .Where(e => e.SupportCardId == card.SupportCardId && e.SupportCardLevel <= card.Level)
                .OrderBy(e => e.Number)
                .Select(e => e.ProduceStepEventDetailId)
                .FirstOrDefault(id => !used.Contains(id));
            if (next is not null)
            {
                remaining.Add(next);
            }
        }
        if (remaining.Count == 0)
        {
            return null;
        }
        var total = run.Master.All<Master.ProduceEventSupportCard>().Count(e => run.SupportCards.Any(c => c.SupportCardId == e.SupportCardId && e.SupportCardLevel <= c.Level) && !used.Contains(e.ProduceStepEventDetailId));
        var opportunities = Math.Max(1, (run.Produce.Steps - run.Progress.StepNumber) * 2);
        var permil = force ? 1000 : Math.Min(900, total * 1000 / opportunities + run.SupportCards.Sum(c => c.EventProbabilityUpPermyriad) / 10);
        return run.Chance(permil) ? remaining[run.Random.Next(remaining.Count)] : null;
    }
}
