using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Misuzu.Server.State;
using Definition = Campus.Common.Proto.Client.Api.ProduceTopResponse.Types.ProduceHighScore;
using External = Campus.Common.Proto.Client.Api.Common.ProduceHighScoreRushExternalProduceReward;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Daily;

public sealed class RushStyles
{
    private const int CardCount = 10;
    private const string PermanentSeries = "Campus mode!!";
    private const string GeneralDrinkId = "pdrink_00-3-005";

    private static readonly ProduceExamEffectType[] Styles =
    [
        ProduceExamEffectType.ExamParameterBuff,
        ProduceExamEffectType.ExamLessonBuff,
        ProduceExamEffectType.ExamReview,
        ProduceExamEffectType.ExamCardPlayAggressive,
        ProduceExamEffectType.ExamConcentration,
        ProduceExamEffectType.ExamFullPower,
    ];

    private static readonly string[] ItemIds =
    [
        "pitem_00-0-013-1",
        "pitem_01-0-014-exam_parameter_buff",
        "pitem_02-0-014-exam_card_play_aggressive",
        "pitem_03-0-015-exam_full_power",
    ];

    private readonly MasterStore _master;
    private readonly Dictionary<ProduceExamEffectType, List<Master.IdolCard>> _idols;

    public RushStyles(MasterStore master, long eventStart)
    {
        _master = master;
        _idols = Styles.ToDictionary(s => s, s => master.All<Master.IdolCard>()
            .Where(i => i.ExamEffectType == s && i.Rarity == IdolCardRarity.Ssr && i.ViewStartTime < eventStart)
            .Where(i => i.SecondProduceCardId.Length == 0 && i.AnotherCostumeId.Length > 0 && i.Name != PermanentSeries)
            .OrderByDescending(i => i.ViewStartTime).ThenBy(i => i.Order)
            .Take(CardCount)
            .ToList());
        CharacterIds = master.All<Master.Character>()
            .Where(c => master.All<Master.IdolCard>().Any(i => i.CharacterId == c.Id))
            .OrderBy(c => c.Order)
            .Select(c => c.Id)
            .ToList();
    }

    public IReadOnlyList<string> CharacterIds { get; }

    public IReadOnlyList<string> CardIds(ProduceExamEffectType style) => _idols[style].Select(i => i.ProduceCardId).Order(StringComparer.Ordinal).ToList();

    public IReadOnlyList<string> RewardItemIds(ProduceExamEffectType style) => _idols[style].Select(i => i.BeforeProduceItemId).Order(StringComparer.Ordinal).ToList();

    public static string StyleItem(MasterStore master, string itemId, string style)
    {
        var index = itemId.IndexOf("-exam_", StringComparison.Ordinal);
        if (index < 0)
        {
            return itemId;
        }
        var styled = $"{itemId[..index]}-{style}";
        return master.Find<Master.ProduceItem>(styled) is null ? itemId : styled;
    }

    public static string UsableDrink(MasterStore master, string drinkId, ProducePlanType plan)
    {
        var poolIds = (master.Find<Master.ProduceDrink>(drinkId)?.ProduceDrinkEffectIds ?? [])
            .Select(id => master.Find<Master.ProduceDrinkEffect>(id)?.ProduceExamEffectId ?? "")
            .Select(id => master.Find<Master.ProduceExamEffect>(id))
            .Where(e => e?.EffectType == ProduceExamEffectType.ExamForcePlayCardSearch)
            .Select(e => master.Find<Master.ProduceCardSearch>(e!.ProduceCardSearchId)?.ProduceCardPoolId ?? "")
            .Where(id => id.Length > 0)
            .ToList();
        var playable = poolIds.All(id => master.Find<Master.ProduceCardPool>(id)?.ProduceCardRatios
            .Any(c => master.Find<Master.ProduceCard>(c.Id, c.UpgradeCount)?.PlanType is { } type && (type == ProducePlanType.Common || type == plan)) == true);
        return playable ? drinkId : GeneralDrinkId;
    }

    public Definition Apply(Definition recorded)
    {
        var definition = recorded.Clone();
        definition.CharacterIds.Clear();
        definition.CharacterIds.AddRange(CharacterIds);
        SetItems(definition.ProduceItemIds);
        SetRewards(definition.ExternalProduceRewards, false);
        foreach (var reward in definition.OverrideExternalProduceRewards.Where(r => r.ProduceItemIds.Count > 0 && _idols.ContainsKey(r.ExamEffectType)))
        {
            reward.ProduceItemIds.Clear();
            reward.ProduceItemIds.AddRange(RewardItemIds(reward.ExamEffectType));
        }
        return definition;
    }

    public ProduceHighScoreGetResponse Apply(ProduceHighScoreGetResponse recorded)
    {
        var screen = recorded.Clone();
        SetItems(screen.ProduceItemIds);
        SetRewards(screen.ExternalProduceRewards, true);
        return screen;
    }

    private void SetItems(ICollection<string> items)
    {
        items.Clear();
        foreach (var id in ItemIds.Where(id => _master.Find<Master.ProduceItem>(id) is not null))
        {
            items.Add(id);
        }
    }

    private void SetRewards(ICollection<External> rewards, bool withItems)
    {
        var drinks = rewards.SelectMany(r => r.ProduceDrinkIds).Distinct().ToList();
        rewards.Clear();
        foreach (var style in Styles)
        {
            var reward = new External { ExamEffectType = style };
            reward.ProduceCardIds.AddRange(CardIds(style));
            if (withItems)
            {
                reward.ProduceItemIds.AddRange(RewardItemIds(style));
            }
            reward.ProduceDrinkIds.AddRange(drinks.Select(d => UsableDrink(_master, d, _idols[style][0].PlanType)).Distinct());
            rewards.Add(reward);
        }
    }
}
