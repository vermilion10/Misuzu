using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Handlers;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;
using Slot = Campus.Common.Proto.Client.Api.PvpRateUnitStageFormation.Types.Slot;

namespace Misuzu.Server.Contests;

public sealed class ContestTeams(MasterStore master, string appVersion, string masterVersion)
{
    private const int DefaultParameter = 100;
    private const int DefaultStamina = 30;
    private const int DefaultPower = 3423;

    private static readonly Dictionary<ProducePlanType, (string IdolCardId, string[] CardIds)> DefaultMembers = new()
    {
        [ProducePlanType.Plan1] = ("i_card-hski-1-000", ["p_card-01-men-0_007", "p_card-01-men-0_007", "p_card-01-act-0_005"]),
        [ProducePlanType.Plan2] = ("i_card-fktn-1-000", ["p_card-02-men-0_011", "p_card-02-men-0_011", "p_card-02-act-0_009"]),
        [ProducePlanType.Plan3] = ("i_card-jsna-1-000", ["p_card-03-men-0_013", "p_card-03-men-0_013", "p_card-03-act-0_020"]),
    };

    private readonly Master.Setting _setting = master.All<Master.Setting>().First();

    public static bool IsFilled(Slot slot) => slot.MainMemory is not null;

    public IReadOnlyList<int> SlotCounts(PvpRateGrade grade) => master.Get<Master.PvpRateUnitSlotUnlock>(grade).SlotCountPerStage;

    public int SupportBonus(UserTransaction tx)
    {
        var bonuses = master.All<Master.SupportCardBonus>().ToLookup(b => b.Rarity);
        return tx.All<UserSupportCard>().Sum(card => master.Find<Master.SupportCard>(card.SupportCardId) is { } definition
            ? bonuses[definition.Rarity].Where(b => b.Level <= card.Level).MaxBy(b => b.Level)?.BonusPermyriad ?? 0
            : 0);
    }

    public List<PvpRateUnitStageFormation> Self(UserTransaction tx, Master.PvpRateConfig config, PvpRateGrade grade)
    {
        var bonus = SupportBonus(tx);
        var conversions = tx.All<UserProduceCardConversion>().Where(c => c.Enable).OrderBy(c => c.BeforeProduceCardId, StringComparer.Ordinal)
            .Select(c => new ProduceCardConversion { BeforeProduceCardId = c.BeforeProduceCardId, AfterProduceCardId = c.AfterProduceCardId }).ToList();
        var unit = tx.Single<UserPvpRateUnit>().StageFormations;
        var counts = SlotCounts(grade);
        var result = new List<PvpRateUnitStageFormation>();
        foreach (var (stage, index) in config.Stages.Select((s, i) => (s, i)))
        {
            var stored = unit.FirstOrDefault(f => f.Stage == stage.StageType)?.Slots;
            var formation = new PvpRateUnitStageFormation { Stage = stage.StageType };
            for (var i = 0; i < counts[index]; i++)
            {
                var slot = new Slot { SupportBonusPermyriad = bonus };
                slot.ProduceCardConversions.AddRange(conversions.Select(c => c.Clone()));
                if (stored is not null && i < stored.Count && Memory(tx, stored[i].MainUserMemoryId) is { } main)
                {
                    slot.MainMemory = main;
                    slot.SubMemory = Memory(tx, stored[i].SubUserMemoryId);
                }
                formation.Slots.Add(slot);
            }
            if (!formation.Slots.Any(IsFilled))
            {
                formation.Slots.Clear();
                formation.Slots.Add(new Slot { MainMemory = DefaultMemory(stage.PlanType), SupportBonusPermyriad = bonus, IsDefault = true });
            }
            result.Add(formation);
        }
        return result;
    }

    public ExamBattleAutoRequest Request(Master.PvpRateConfig config, IReadOnlyList<PvpRateUnitStageFormation> self, IReadOnlyList<PvpRateUnitStageFormation>? rival, Random random)
    {
        var request = new ExamBattleAutoRequest { AppVersion = appVersion, MasterVersion = masterVersion, MasterHash = master.Version, ExamSettingId = config.ExamSettingId };
        for (var i = 0; i < config.Stages.Count; i++)
        {
            var stage = config.Stages[i];
            var row = new ExamBattleAutoStage
            {
                LimitTurn = stage.Turn,
                ProduceExamGimmickEffectGroupId = stage.ProduceExamGimmickEffectGroupId,
                Vocal = stage.Vocal,
                Dance = stage.Dance,
                Visual = stage.Visual,
            };
            row.SelfPlayers.AddRange(self[i].Slots.Where(IsFilled).Select(s => Player(config, stage, s, random)));
            row.RivalPlayers.AddRange((rival?[i].Slots ?? []).Where(IsFilled).Select(s => Player(config, stage, s, random)));
            request.Stages.Add(row);
        }
        return request;
    }

    public int Power(Slot slot, bool convert)
    {
        var (main, sub) = (slot.MainMemory, slot.SubMemory);
        var parameters = Parameter(main.Vocal, sub?.Vocal) + Parameter(main.Dance, sub?.Dance) + Parameter(main.Visual, sub?.Visual);
        var evaluation = Cards(slot, convert).Sum(Evaluation) + main.ExamBattleProduceItemIds.Sum(id => master.Find<Master.ProduceItem>(id)?.Evaluation ?? 0);
        return (int)(((long)parameters * _setting.MemoryPowerParameterCoefficientPermil
            + (long)evaluation * _setting.MemoryPowerProduceResourceEvaluationCoefficientPermil
            + (long)Stamina(main, sub) * _setting.MemoryPowerStaminaCoefficientPermil) / 1000);
    }

    public int Power(IEnumerable<PvpRateUnitStageFormation> formations, bool convert)
    {
        return formations.SelectMany(f => f.Slots).Where(s => IsFilled(s) && !s.IsDefault).Sum(s => Power(s, convert));
    }

    public bool IsKnown(Memory memory)
    {
        return memory.PlanType is ProducePlanType.Plan1 or ProducePlanType.Plan2 or ProducePlanType.Plan3
            && master.Find<Master.IdolCard>(memory.IdolCardId) is not null
            && memory.ExamBattleProduceCards.All(c => master.Find<Master.ProduceCard>(c.Id, c.UpgradeCount) is not null)
            && memory.ExamBattleProduceItemIds.All(id => master.Find<Master.ProduceItem>(id) is not null);
    }

    private Memory? Memory(UserTransaction tx, string userMemoryId)
    {
        if (userMemoryId.Length == 0 || tx.Find<UserMemory>(userMemoryId) is not { } row)
        {
            return null;
        }
        var memory = MessageCopy.ByName(row, new Memory());
        return IsKnown(memory) ? memory : null;
    }

    private Memory DefaultMemory(ProducePlanType plan)
    {
        var (idolCardId, cardIds) = DefaultMembers.GetValueOrDefault(plan, DefaultMembers[ProducePlanType.Plan1]);
        var idol = master.Get<Master.IdolCard>(idolCardId);
        var memory = new Memory
        {
            Grade = ResultGrade.D,
            Power = DefaultPower,
            CharacterId = idol.CharacterId,
            IdolCardId = idol.Id,
            PlanType = idol.PlanType,
            NoProduceHistory = true,
            Vocal = DefaultParameter,
            Dance = DefaultParameter,
            Visual = DefaultParameter,
            Stamina = DefaultStamina,
        };
        memory.ExamBattleProduceCards.AddRange(cardIds.Prepend(idol.ProduceCardId).Select(id => new ProduceCard { Id = id }));
        memory.ExamBattleProduceItemIds.Add(idol.BeforeProduceItemId);
        return memory;
    }

    private ExamBattleAutoPlayer Player(Master.PvpRateConfig config, Master.PvpRateConfig.Types.Stage stage, Slot slot, Random random)
    {
        var (main, sub) = (slot.MainMemory, slot.SubMemory);
        var player = new ExamBattleAutoPlayer
        {
            CharacterId = main.CharacterId,
            IdolCardId = main.IdolCardId,
            PlanType = main.PlanType,
            ExamEffectType = master.Get<Master.IdolCard>(main.IdolCardId).ExamEffectType,
            IdolCardLevelLimitRank = main.IdolCardLevelLimitRank,
            IdolCardPotentialRank = main.IdolCardPotentialRank,
            IsPrimaStella = main.IsPrimaStella,
            Power = Power(slot, true),
            Seed = random.Next(1, int.MaxValue),
            Vocal = Parameter(main.Vocal, sub?.Vocal),
            Dance = Parameter(main.Dance, sub?.Dance),
            Visual = Parameter(main.Visual, sub?.Visual),
            MaxStamina = Stamina(main, sub),
        };
        var penalty = new[] { Penalty(player.Vocal, stage.Vocal), Penalty(player.Dance, stage.Dance), Penalty(player.Visual, stage.Visual) }.Max();
        var curve = master.All<Master.ProduceExamBattleScoreConfig>().Where(c => c.Id == stage.ProduceExamBattleScoreConfigId).OrderBy(c => c.Parameter).ToList();
        player.VocalBonusPermil = Bonus(curve, player.Vocal, c => c.VocalPermil, penalty, slot.SupportBonusPermyriad);
        player.DanceBonusPermil = Bonus(curve, player.Dance, c => c.DancePermil, penalty, slot.SupportBonusPermyriad);
        player.VisualBonusPermil = Bonus(curve, player.Visual, c => c.VisualPermil, penalty, slot.SupportBonusPermyriad);
        player.ProduceCards.AddRange(master.Get<Master.PvpRateCommonProduceCard>(config.PvpRateCommonProduceCardId, main.PlanType).ProduceCards.Select(c => c.Clone()));
        player.ProduceCards.AddRange(Cards(slot, true).Select(c => c.Clone()));
        player.ProduceItemIds.AddRange(stage.ProduceItemIds);
        player.ProduceItemIds.AddRange(main.ExamBattleProduceItemIds);
        return player;
    }

    private List<ProduceCard> Cards(Slot slot, bool convert)
    {
        var replaced = convert ? slot.ProduceCardConversions.Select(c => c.BeforeProduceCardId).ToHashSet(StringComparer.Ordinal) : [];
        var cards = new List<ProduceCard>();
        var unique = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var card in slot.MainMemory.ExamBattleProduceCards.Concat(slot.SubMemory?.ExamBattleProduceCards ?? []).Where(c => !replaced.Contains(c.Id)))
        {
            if (master.Find<Master.ProduceCard>(card.Id, card.UpgradeCount)?.NoDeckDuplication == true)
            {
                if (unique.TryGetValue(card.Id, out var index))
                {
                    if (Evaluation(card) > Evaluation(cards[index]))
                    {
                        cards[index] = card;
                    }
                    continue;
                }
                unique[card.Id] = cards.Count;
            }
            cards.Add(card);
        }
        return cards.OrderBy(c => c.Id, StringComparer.Ordinal).ThenBy(c => c.UpgradeCount).ToList();
    }

    private int Evaluation(ProduceCard card)
    {
        if (master.Find<Master.ProduceCard>(card.Id, card.UpgradeCount) is not { } definition)
        {
            return 0;
        }
        var customize = master.Find<Master.ProduceCardCustomizeRarityEvaluation>(definition.Rarity)?.Evaluation ?? 0;
        return definition.Evaluation + card.Customizes.Sum(c => c.CustomizeCount) * customize;
    }

    private int Parameter(int main, int? sub) => main + (sub ?? 0) * _setting.ExamBattleSubMemoryParameterPermil / 1000;

    private int Stamina(Memory main, Memory? sub) => main.Stamina + (sub?.Stamina ?? 0) * _setting.ExamBattleSubMemoryStaminaPermil / 1000;

    private int Penalty(int parameter, int weight)
    {
        var (min, max) = (_setting.ProduceExamBattleScorePenaltyMinPermil, _setting.ProduceExamBattleScorePenaltyMaxPermil);
        return parameter >= weight ? 0 : min + (max - min) * (weight - parameter) / weight;
    }

    private static int Bonus(List<Master.ProduceExamBattleScoreConfig> curve, int parameter, Func<Master.ProduceExamBattleScoreConfig, int> permil, int penalty, int support)
    {
        var value = Interpolate(curve, parameter, permil) * (1000 - penalty) / 1000;
        return (int)CeilingToTen((CeilingToTen(value) + 1000) * (10000 + support) / 10000);
    }

    private static long Interpolate(List<Master.ProduceExamBattleScoreConfig> curve, int parameter, Func<Master.ProduceExamBattleScoreConfig, int> permil)
    {
        if (curve.Count == 0)
        {
            return 0;
        }
        if (parameter <= curve[0].Parameter)
        {
            return permil(curve[0]);
        }
        for (var i = 1; i < curve.Count; i++)
        {
            if (parameter <= curve[i].Parameter)
            {
                var (low, high) = (curve[i - 1], curve[i]);
                long width = high.Parameter - low.Parameter;
                return (permil(low) * width + (long)(permil(high) - permil(low)) * (parameter - low.Parameter) + width - 1) / width;
            }
        }
        return permil(curve[^1]);
    }

    private static long CeilingToTen(long value) => (value + 9) / 10 * 10;
}
