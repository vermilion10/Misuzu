using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Handlers;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class ExamReplays
{
    private const string Table = "ProduceExamReplay";

    private static readonly ProduceStepType[] Steps = [ProduceStepType.AuditionMid1, ProduceStepType.AuditionMid2, ProduceStepType.AuditionFinal];

    public static string AppVersion { get; set; } = "";

    public static string MasterVersion { get; set; } = "";

    public static void Clear(UserTransaction tx)
    {
        foreach (var step in Steps)
        {
            tx.DeleteLocal(Table, step);
        }
    }

    public static void Begin(ProduceRun run)
    {
        if (Snapshot(run) is { } situation)
        {
            run.Transaction.PutLocal(Table, situation, run.Progress.StepType);
        }
        else
        {
            run.Transaction.DeleteLocal(Table, run.Progress.StepType);
        }
    }

    public static void End(ProduceRun run, IEnumerable<ExamAction> actions)
    {
        if (run.Transaction.FindLocal<ExamContestSituation>(Table, run.Progress.StepType) is not { } situation)
        {
            return;
        }
        var player = situation.Stages[0].SelfSections[0].Player;
        player.ExamActions.Clear();
        player.ExamActions.AddRange(actions);
        run.Transaction.PutLocal(Table, situation, run.Progress.StepType);
    }

    public static ExamContestSituation? Find(UserTransaction tx, ProduceStepType step)
    {
        return tx.FindLocal<ExamContestSituation>(Table, step) is { } situation && situation.Stages[0].SelfSections[0].Player.ExamActions.Count > 0 ? situation : null;
    }

    public static ExamContestSituation? Snapshot(ProduceRun run)
    {
        var p = run.Progress;
        var row = run.Transaction.All<UserProduceProgressAudition>().FirstOrDefault();
        var difficulty = Audition.Difficulty(run, p.StepType, p.StepSelectNumber);
        if (row is null || difficulty is null || run.Master.Find<Master.ProduceExamBattleConfig>(difficulty.ProduceExamBattleConfigId) is not { } config)
        {
            return null;
        }
        var idol = run.Master.Get<Master.IdolCard>(p.IdolCardId);
        var player = new ExamContestPlayer
        {
            Seed = p.ExamSeedValue,
            CharacterId = p.CharacterId,
            IdolCardId = p.IdolCardId,
            IdolCardSkinId = p.IdolCardSkinId,
            ExamEffectType = idol.ExamEffectType,
            IdolCardLevelLimitRank = p.IdolCardLevelLimitRank,
            IdolCardPotentialRank = p.IdolCardPotentialRank,
            IsPrimaStella = p.IsPrimaStella,
            Vocal = p.Vocal,
            Dance = p.Dance,
            Visual = p.Visual,
            VocalBonusPermil = Bonus(p, row, row.VocalPermil),
            DanceBonusPermil = Bonus(p, row, row.DancePermil),
            VisualBonusPermil = Bonus(p, row, row.VisualPermil),
            MaxStamina = p.MaxStamina,
            Stamina = p.Stamina,
        };
        player.ProduceCards.AddRange(run.ActiveDeck().Select(c =>
        {
            var card = new ProduceCard { Id = c.ProduceCardId, UpgradeCount = c.UpgradeCount };
            card.Customizes.AddRange(c.Customizes);
            return card;
        }));
        player.ProduceItems.AddRange(p.ProduceItems.Select(i => new ProduceItem { ProduceItemId = i.ProduceItemId }));
        player.ProduceCustomizeItemIds.AddRange(run.Transaction.All<UserProduceProgressProduceCustomizeItem>().OrderBy(i => i.Number).Select(i => i.ProduceCustomizeItemId));
        player.ProduceDrinkIds.AddRange(p.ProduceDrinkIds);
        player.SupportCards.AddRange(run.SupportCards.Select(s => new ExamSupportCard { SupportCardId = s.SupportCardId, ProduceCardUpgradePermil = s.ProduceCardUpgradePermil }));
        var stage = new ExamContestStage
        {
            PlanType = idol.PlanType,
            ProduceExamGimmickEffectGroupId = difficulty.ProduceExamGimmickEffectGroupId,
            ProduceExamBattleNpcGroupId = difficulty.ProduceExamBattleNpcGroupId,
        };
        stage.ExcludeProduceCardIds.AddRange(p.ExcludeProduceCardIds);
        stage.ExamStatusEnchants.AddRange(p.ExamStatusEnchants.Select(e => MessageCopy.ByName(e, new ExamStatusEnchant())));
        stage.ExamPermanentStatusEnchants.AddRange(p.ExamPermanentAuditionStatusEnchants.Select(e => MessageCopy.ByName(e, new ExamStatusEnchant())));
        stage.SelfSections.Add(new ExamContestSection { LimitTurn = config.Turn, Player = player });
        var situation = new ExamContestSituation
        {
            AppVersion = AppVersion,
            MasterVersion = MasterVersion,
            MasterHash = run.Master.Version,
            IsStaticTurnParameterType = config.IsStaticTurnParameterType,
            Vocal = config.Vocal,
            Dance = config.Dance,
            Visual = config.Visual,
            ExamSettingId = run.Produce.ExamSettingId,
        };
        situation.Stages.Add(stage);
        return situation;
    }

    private static int Bonus(UserProduceProgress p, UserProduceProgressAudition row, int permil)
    {
        var value = (decimal)permil * (1000 + p.AuditionEffectParameterBonusPermil) / 1000 * (1000 + row.VoteBonusPermil + row.StarBonusPermil) / 1000;
        return (int)Math.Ceiling(value / 10) * 10;
    }
}
