using System.Text.RegularExpressions;
using Campus.Common.Proto.Client.Enums;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static partial class CardSearch
{
    public static string? FromTriggerId(string triggerId)
    {
        var at = triggerId.IndexOf("p_card_search-", StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }
        return StatSuffix().Replace(triggerId[at..], "");
    }

    public static bool Matches(ProduceRun run, string searchId, Master.ProduceCard card)
    {
        var search = run.Master.All<Master.ProduceCardSearch>().FirstOrDefault(s => s.Id == searchId);
        if (search is not null)
        {
            if (search.CardRarities.Count > 0 && !search.CardRarities.Contains(card.Rarity)) return false;
            if (search.ProduceCardIds.Count > 0 && !search.ProduceCardIds.Contains(card.Id)) return false;
            if (search.UpgradeCounts.Count > 0 && !search.UpgradeCounts.Contains(card.UpgradeCount)) return false;
            if (search.PlanType != ProducePlanType.Unknown && card.PlanType != search.PlanType) return false;
            if (search.CardCategories.Count > 0 && !search.CardCategories.Contains(card.Category)) return false;
            if (search.EffectGroupIds.Count > 0 && !search.EffectGroupIds.Any(card.EffectGroupIds.Contains)) return false;
            if (search.CardSearchTag.Length > 0 && card.SearchTag != search.CardSearchTag) return false;
            if (search.CostType != ExamCostType.Unknown && card.CostType != search.CostType) return false;
            return true;
        }
        var tokens = searchId.Split('-');
        var rarities = new List<ProduceCardRarity>();
        foreach (var token in tokens)
        {
            switch (token)
            {
                case "n": rarities.Add(ProduceCardRarity.N); break;
                case "r": rarities.Add(ProduceCardRarity.R); break;
                case "sr": rarities.Add(ProduceCardRarity.Sr); break;
                case "ssr": rarities.Add(ProduceCardRarity.Ssr); break;
                case "legend": rarities.Add(ProduceCardRarity.Legend); break;
            }
        }
        if (rarities.Count > 0 && !rarities.Contains(card.Rarity)) return false;
        if (tokens.Contains("active_skill") && card.Category != ProduceCardCategory.ActiveSkill) return false;
        if (tokens.Contains("mental_skill") && card.Category != ProduceCardCategory.MentalSkill) return false;
        return true;
    }

    [GeneratedRegex(@"-(vocal|dance|visual|produce_point|stamina_ratio)-\d{4}_\d{4}$")]
    private static partial Regex StatSuffix();
}
