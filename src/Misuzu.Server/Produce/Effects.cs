using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class Effects
{
    public static bool Apply(ProduceRun run, Master.ProduceEffect effect, ProduceTriggerOrigin origin, object? owner, ILogger? logger = null, string? triggerId = null)
    {
        if (effect.ProduceEffectType is ProduceEffectType.ExamStatusEnchant)
        {
            return false;
        }
        var p = run.Progress;
        var value = run.Roll(effect.EffectValueMin, effect.EffectValueMax);
        var result = run.AddEffectResult(effect, origin, value);
        var support = owner as UserProduceProgressSupportCard;
        if (!run.ResolvingQueue && !Choices.IsChoice(effect) && Choices.HasPendingChoice(run))
        {
            Choices.QueueAuto(run, effect, origin, result, triggerId);
            return false;
        }
        if (Choices.TryHandle(run, effect, origin, result))
        {
            return true;
        }
        switch (effect.ProduceEffectType)
        {
            case ProduceEffectType.VocalAddition: ChangeParameter(run, result, ProduceParameterType.Vocal, value); break;
            case ProduceEffectType.DanceAddition: ChangeParameter(run, result, ProduceParameterType.Dance, value); break;
            case ProduceEffectType.VisualAddition: ChangeParameter(run, result, ProduceParameterType.Visual, value); break;
            case ProduceEffectType.VocalDown: ChangeParameter(run, result, ProduceParameterType.Vocal, -value); break;
            case ProduceEffectType.DanceDown: ChangeParameter(run, result, ProduceParameterType.Dance, -value); break;
            case ProduceEffectType.VisualDown: ChangeParameter(run, result, ProduceParameterType.Visual, -value); break;
            case ProduceEffectType.VocalGrowthRateAddition: p.VocalGrowthRatePermil += value; break;
            case ProduceEffectType.DanceGrowthRateAddition: p.DanceGrowthRatePermil += value; break;
            case ProduceEffectType.VisualGrowthRateAddition: p.VisualGrowthRatePermil += value; break;
            case ProduceEffectType.VocalGrowthRateDown: p.VocalGrowthRatePermil -= value; break;
            case ProduceEffectType.DanceGrowthRateDown: p.DanceGrowthRatePermil -= value; break;
            case ProduceEffectType.VisualGrowthRateDown: p.VisualGrowthRatePermil -= value; break;
            case ProduceEffectType.StaminaRecoverFix:
            case ProduceEffectType.StaminaRecoverMultiple:
            case ProduceEffectType.StaminaReduceFix:
            case ProduceEffectType.StaminaReduceMultiple:
                ApplyStamina(run, effect.ProduceEffectType, value, result);
                break;
            case ProduceEffectType.MaxStaminaAddition:
                result.BeforeMaxStamina = p.MaxStamina;
                result.BeforeStamina = p.Stamina;
                p.MaxStamina += value;
                p.Stamina += value;
                result.AfterMaxStamina = p.MaxStamina;
                result.AfterStamina = p.Stamina;
                break;
            case ProduceEffectType.VoteCountAddition:
                result.BeforeVoteCount = p.VoteCount;
                p.VoteCount += value * (1000 + p.EventBusinessVoteCountPermil) / 1000;
                result.AfterVoteCount = p.VoteCount;
                break;
            case ProduceEffectType.ProducePointAddition:
                result.BeforeProducePoint = p.ProducePoint;
                p.ProducePoint += p.ProducePointGetDisableTurn > 0 ? 0 : value * (1000 + p.ProducePointAdditionValueRatePermil) / 1000;
                result.AfterProducePoint = p.ProducePoint;
                break;
            case ProduceEffectType.ProducePointAdditionDisableTrigger:
                result.BeforeProducePoint = p.ProducePoint;
                p.ProducePoint += value;
                result.AfterProducePoint = p.ProducePoint;
                break;
            case ProduceEffectType.ProducePointReduceFix:
                result.BeforeProducePoint = p.ProducePoint;
                p.ProducePoint = Math.Max(0, p.ProducePoint - value);
                result.AfterProducePoint = p.ProducePoint;
                break;
            case ProduceEffectType.ProducePointAdditionValueUp: p.ProducePointAdditionValueRatePermil += value; break;
            case ProduceEffectType.ProducePointAdditionValueDown: p.ProducePointAdditionValueRatePermil -= value; break;
            case ProduceEffectType.StaminaRecoverValueUp: p.StaminaRecoverValueRatePermil += value; break;
            case ProduceEffectType.StaminaRecoverValueDown: p.StaminaRecoverValueRatePermil -= value; break;
            case ProduceEffectType.StaminaReduceValueUp: p.StaminaReduceValueRatePermil += value; break;
            case ProduceEffectType.StaminaReduceValueDown: p.StaminaReduceValueRatePermil -= value; break;
            case ProduceEffectType.AuditionParameterBonusMultiple: p.AuditionEffectParameterBonusPermil += value; break;
            case ProduceEffectType.HighScoreGoldAddition:
                result.BeforeHighScoreGold = p.HighScoreGold;
                p.HighScoreGold += value;
                result.AfterHighScoreGold = p.HighScoreGold;
                break;
            case ProduceEffectType.ProduceCardChangeUpgrade: Choices.ChangeUpgrade(run, effect, result); break;
            case ProduceEffectType.StarPermilUp: p.StarPermil += value; break;
            case ProduceEffectType.ShopProduceCardPriceDiscountMultiple:
                Shop.AddDiscount(run, effect.ProduceCardSearchId, value, false);
                break;
            case ProduceEffectType.ShopProduceCardPriceDiscountMultiplePermanent:
                Shop.AddDiscount(run, effect.ProduceCardSearchId, value, true);
                break;
            case ProduceEffectType.BeforeAuditionRefreshStaminaUp:
                break;
            case ProduceEffectType.StarAddition: p.Star += value * (1000 + p.StarPermil) / 1000; break;
            case ProduceEffectType.LessonSpChangeRatePermilAddition:
                p.LessonVocalSpChangeRatePermil += value;
                p.LessonDanceSpChangeRatePermil += value;
                p.LessonVisualSpChangeRatePermil += value;
                break;
            case ProduceEffectType.LessonVocalSpChangeRatePermilAddition: p.LessonVocalSpChangeRatePermil += value; break;
            case ProduceEffectType.LessonDanceSpChangeRatePermilAddition: p.LessonDanceSpChangeRatePermil += value; break;
            case ProduceEffectType.LessonVisualSpChangeRatePermilAddition: p.LessonVisualSpChangeRatePermil += value; break;
            case ProduceEffectType.ProduceCardSelectRerollCountUp: p.ProduceCardRemainSelectRerollCount += value; break;
            case ProduceEffectType.ProduceCardExcludeCountUp: p.ProduceCardRemainExcludeCount += value; break;
            case ProduceEffectType.ShopRerollCountUp: p.ShopRemainRerollCount += value; break;
            case ProduceEffectType.EventBusinessVoteCountUp: p.EventBusinessVoteCountPermil += value; break;
            case ProduceEffectType.EventBusinessVoteCountDown: p.EventBusinessVoteCountPermil -= value; break;
            case ProduceEffectType.EventSchoolStaminaUp: p.EventSchoolStaminaPermil += value; break;
            case ProduceEffectType.EventSchoolStaminaDown: p.EventSchoolStaminaPermil -= value; break;
            case ProduceEffectType.EventActivityProducePointUp: p.EventActivityProducePointPermil += value; break;
            case ProduceEffectType.EventActivityProducePointDown: p.EventActivityProducePointPermil -= value; break;
            case ProduceEffectType.AuditionNpcEnhance: p.AuditionNpcEnhancePermil += value; break;
            case ProduceEffectType.ExamPermanentAuditionStatusEnchant:
                p.ExamPermanentAuditionStatusEnchants.Add(new UserProduceProgress.Types.ExamStatusEnchant { OriginType = origin.OriginType, OriginOwnerId = origin.OriginOwnerId, OriginId = origin.OriginId, Id = effect.ProduceExamStatusEnchantId });
                break;
            case ProduceEffectType.AuditionNpcWeaken: p.AuditionNpcEnhancePermil -= value; break;
            case ProduceEffectType.LessonPresentProduceCardRewardCountUp: p.LessonPresentAdditionalProduceCardRewardCount += value; break;
            case ProduceEffectType.LessonPresentProduceCardRewardCountDown: p.LessonPresentAdditionalProduceCardRewardCount -= value; break;
            case ProduceEffectType.CustomizeProduceCardCountUp: p.CustomizeAdditionalProduceCardCount += value; break;
            case ProduceEffectType.ProduceDrinkPossessLimitUp: p.ProduceDrinkPossessAdditionalCount += value; break;
            case ProduceEffectType.VocalLimitUp: p.VocalAdditionalLimit += value; break;
            case ProduceEffectType.DanceLimitUp: p.DanceAdditionalLimit += value; break;
            case ProduceEffectType.VisualLimitUp: p.VisualAdditionalLimit += value; break;
            case ProduceEffectType.ParameterLimitUp:
                p.VocalAdditionalLimit += value;
                p.DanceAdditionalLimit += value;
                p.VisualAdditionalLimit += value;
                break;
            case ProduceEffectType.ProducePointGetDisable: p.ProducePointGetDisableTurn += value; break;
            case ProduceEffectType.ProduceItemGetDisable: p.ProduceItemGetDisableTurn += value; break;
            case ProduceEffectType.ProduceDrinkGetDisable: p.ProduceDrinkGetDisableTurn += value; break;
            case ProduceEffectType.StaminaRecoverDisable: p.StaminaRecoverDisableTurn += value; break;
            case ProduceEffectType.IdolCardProduceCardCustomizeEnable: p.EnableIdolCardProduceCardCustomize = true; break;
            case ProduceEffectType.AuditionVoteCountUp:
            case ProduceEffectType.AuditionVoteCountDown:
                break;
            case ProduceEffectType.SupportCardEventParameterAdditionValueUp:
                if (support is not null) support.EventParameterAdditionValueUpPermil += value;
                break;
            case ProduceEffectType.SupportCardEventStaminaRecoverUp:
                if (support is not null) support.EventStaminaRecoverUpPermil += value;
                break;
            case ProduceEffectType.SupportCardEventProducePointAdditionValueUp:
                if (support is not null) support.EventProducePointAdditionValueUpPermil += value;
                break;
            case ProduceEffectType.SupportCardEventProbabilityUp:
                if (support is not null) support.EventProbabilityUpPermyriad += value;
                break;
            case ProduceEffectType.SupportCardProduceCardUpgradeProbabilityUp:
                if (support is not null) support.EventProduceCardUpgrade = value > 0;
                break;
            default:
                logger?.LogWarning("Produce effect type {Type} ({Effect}) is not implemented yet", effect.ProduceEffectType, effect.Id);
                break;
        }
        return true;
    }

    public static void ChangeParameter(ProduceRun run, ProduceEffectResult result, ProduceParameterType type, int amount)
    {
        var before = run.Parameter(type);
        run.AddParameter(type, amount);
        var after = run.Parameter(type);
        switch (type)
        {
            case ProduceParameterType.Vocal: result.BeforeVocal = before; result.AfterVocal = after; break;
            case ProduceParameterType.Dance: result.BeforeDance = before; result.AfterDance = after; break;
            case ProduceParameterType.Visual: result.BeforeVisual = before; result.AfterVisual = after; break;
        }
    }

    private static void ApplyStamina(ProduceRun run, ProduceEffectType type, int value, ProduceEffectResult result)
    {
        var p = run.Progress;
        result.BeforeStamina = p.Stamina;
        switch (type)
        {
            case ProduceEffectType.StaminaRecoverFix:
                if (p.StaminaRecoverDisableTurn == 0) run.ChangeStamina(value * (1000 + p.StaminaRecoverValueRatePermil) / 1000);
                break;
            case ProduceEffectType.StaminaRecoverMultiple:
                if (p.StaminaRecoverDisableTurn == 0) run.ChangeStamina(p.MaxStamina * value / 1000);
                break;
            case ProduceEffectType.StaminaReduceFix:
                run.ChangeStamina(-(value * (1000 + p.StaminaReduceValueRatePermil) / 1000));
                break;
            case ProduceEffectType.StaminaReduceMultiple:
                run.ChangeStamina(-(p.MaxStamina * value / 1000));
                break;
        }
        result.AfterStamina = p.Stamina;
    }
}
