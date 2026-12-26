using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Google.Protobuf;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Cards;

public sealed partial class Gacha
{
    private const int TotalWeight = 100000;
    private const int IdolShare = 40000;
    private const int SsrRarity = 3;
    private const int ExchangePrice = 200;
    private const int SupportExchangeOffset = 100000000;
    private const string PlatinumPrefix = "gasha-00000-standard-";
    private const string Guaranteed = "確定";

    private Lazy<Dictionary<string, Common.Gasha>> Known { get; } = new(() => replay.Every("/client.api.Home/Enter").OfType<HomeEnterResponse>()
        .SelectMany(r => r.Gashas)
        .GroupBy(g => g.Id)
        .ToDictionary(g => g.Key, g => g.Last()));

    public Common.Gasha? Banner(string gashaId, DateTimeOffset now)
    {
        return Banners(now).FirstOrDefault(g => g.Id == gashaId);
    }

    public List<Common.Gasha> NoticeBanners(string noticeId, DateTimeOffset now)
    {
        return noticeId.Length == 0 ? [] : Banners(now).Where(g => g.NoticeId == noticeId).OrderBy(g => g.Order).ToList();
    }

    private List<Common.Gasha> Banners(DateTimeOffset now)
    {
        var banners = (replay.Find("/client.api.Home/Enter") as HomeEnterResponse)?.Gashas.Select(g => g.Clone()).ToList() ?? [];
        var names = banners.Select(g => g.Name).ToHashSet();
        var order = banners.Where(g => g.Id.StartsWith(PlatinumPrefix, StringComparison.Ordinal)).Select(g => g.Order).DefaultIfEmpty(0).Max();
        banners.AddRange(Known.Value.Values
            .Where(g => !names.Contains(g.Name) && HasRecordedRates(g))
            .OrderByDescending(g => g.StartTime)
            .ThenBy(g => g.Order)
            .Select(g =>
            {
                var banner = g.Clone();
                banner.Order = ++order;
                return banner;
            }));
        foreach (var banner in banners.Where(g => g.EndTime > 0 && g.EndTime < now.ToUnixTimeMilliseconds() && HasRecordedRates(g)))
        {
            banner.EndTime = 0;
            if (banner.GashaPoint is { } point)
            {
                point.EndTime = 0;
            }
        }
        return banners;
    }

    private bool HasRecordedRates(Common.Gasha banner) => banner.Type switch
    {
        GashaType.Default => RecordedRates(banner.Id) is not null,
        GashaType.SelectPickup => RecordedSelectRates(banner.Id) is not null,
        GashaType.Continuous => Recorded<GashaGetContinuousProbabilityResponse>("GetContinuousProbability", new GashaGetContinuousProbabilityRequest { GashaId = banner.Id }) is not null,
        _ => false,
    };

    private T? Recorded<T>(string call, IMessage request) where T : class
    {
        return replay.FindExact("/client.api.Gasha/" + call, request) as T;
    }

    private DefaultGashaProbability? RecordedRates(string gashaId)
    {
        return Recorded<GashaGetProbabilityResponse>("GetProbability", new GashaGetProbabilityRequest { GashaId = gashaId })?.Probability;
    }

    public DefaultGashaProbability Rates(string gashaId, DateTimeOffset now)
    {
        return RecordedRates(gashaId) ?? Rates(Banner(gashaId, now) ?? throw NoRates(gashaId));
    }

    private DefaultGashaProbability Rates(Common.Gasha banner)
    {
        if (RecordedRates(banner.Id) is { } recorded)
        {
            return recorded;
        }
        var button = banner.GashaButtons.Select(b => master.Find<Master.GashaButton>(b.Id)).FirstOrDefault(b => b is not null) ?? throw NoRates(banner.Id);
        var guaranteed = button.AppealType == GashaButtonAppealType.FixSsr || banner.Name.Contains(Guaranteed, StringComparison.Ordinal);
        if (guaranteed && button.FixRewardCount == 0)
        {
            return new DefaultGashaProbability { Probability = GuaranteedSsr(banner) };
        }
        var platinum = Platinum() ?? throw NoRates(banner.Id);
        return guaranteed ? new DefaultGashaProbability { Probability = platinum.Probability, FixProbability = GuaranteedSsr(banner) } : platinum;
    }

    private DefaultGashaProbability? Platinum()
    {
        return Known.Value.Values
            .Where(g => g.Id.StartsWith(PlatinumPrefix, StringComparison.Ordinal))
            .OrderByDescending(g => g.StartTime)
            .Select(g => RecordedRates(g.Id))
            .FirstOrDefault(r => r is not null);
    }

    private static GashaProbability GuaranteedSsr(Common.Gasha banner)
    {
        int idols = banner.PickupIdolCardSkinIds.Count, supports = banner.PickupSupportCardIds.Count;
        if (idols + supports == 0)
        {
            throw NoRates(banner.Id);
        }
        var idolTotal = supports == 0 ? TotalWeight : idols == 0 ? 0 : IdolShare;
        var rates = new GashaProbability();
        rates.GashaRarityProbabilities.Add(new GashaRarityProbability { Rarity = SsrRarity, TenPermyriadProbability = TotalWeight });
        if (idols > 0)
        {
            var rarity = new IdolCardRarityProbability { Rarity = IdolCardRarity.Ssr, TenPermyriadProbability = idolTotal };
            rarity.Probabilities.AddRange(banner.PickupIdolCardSkinIds.Select(id => new IdolCardProbability { IdolCardSkinId = id, TenPermyriadProbability = Share(idolTotal, idols) }));
            if (idols == 1)
            {
                rarity.Probabilities[0].Rewards.AddRange(banner.PickupProduceCardSkinIds.Select(id => new Common.Reward { ResourceType = ResourceType.ProduceCardSkin, ResourceId = id, Quantity = 1 }));
            }
            rates.IdolCardRarityProbabilities.Add(rarity);
        }
        if (supports > 0)
        {
            var rarity = new SupportCardRarityProbability { Rarity = SupportCardRarity.Ssr, TenPermyriadProbability = TotalWeight - idolTotal };
            rarity.Probabilities.AddRange(banner.PickupSupportCardIds.Select(id => new SupportCardProbability { SupportCardId = id, TenPermyriadProbability = Share(TotalWeight - idolTotal, supports) }));
            rates.SupportCardRarityProbabilities.Add(rarity);
        }
        return rates;
    }

    private static int Share(int total, int count) => (int)Math.Round((double)total / count, MidpointRounding.AwayFromZero);

    private static GameErrorException NoRates(string gashaId) => GameErrorException.Invalid($"gasha {gashaId} has no recorded rates");

    public string Precaution(string gashaId, DateTimeOffset now)
    {
        if (Recorded<GashaGetPrecautionResponse>("GetPrecaution", new GashaGetPrecautionRequest { GashaId = gashaId }) is { } recorded)
        {
            return recorded.Precaution;
        }
        if (Banner(gashaId, now) is not { } banner)
        {
            return "";
        }
        var buttons = banner.GashaButtons.Select(b => master.Find<Master.GashaButton>(b.Id)).OfType<Master.GashaButton>().ToList();
        var lines = new List<string>
        {
            "■注意事項",
            $"・「{banner.Name}」で出現するプロデュースアイドル/サポートカードの提供割合は、【提供割合】をご確認ください。",
            "・本ガシャからは重複するプロデュースアイドル/サポートカードが出現する可能性があります。",
        };
        if (buttons.Any(b => b.FixRewardCount > 0))
        {
            var ssr = buttons.Any(b => b.AppealType == GashaButtonAppealType.FixSsr) || banner.Name.Contains(Guaranteed, StringComparison.Ordinal);
            lines.Add($"・10連ガシャのうち1回は「{(ssr ? "SSR" : "SR以上")}」が確定で出現します。");
        }
        if (buttons.Any(b => b.LimitType == GashaLimitType.Daily))
        {
            lines.Add("・1日1回限定で引けるガシャは、毎日5:00にリセットされます。");
        }
        lines.Add(banner.GashaPoint is { } point ? $"・1枚獲得するごとに『{point.Name}』を「1Pt」獲得できます。" : "・本ガシャからは『交換Pt』を獲得できません。");
        return string.Join('\n', lines);
    }

    private GashaGetPointExchangeResponse? RecordedExchange(string gashaPointId)
    {
        return Recorded<GashaGetPointExchangeResponse>("GetPointExchange", new GashaGetPointExchangeRequest { GashaPointId = gashaPointId });
    }

    public GashaGetPointExchangeResponse? Exchange(string gashaPointId, DateTimeOffset now)
    {
        var exchange = RecordedExchange(gashaPointId)?.Clone();
        var banner = Banners(now).FirstOrDefault(g => g.GashaPoint?.GashaPointId == gashaPointId);
        if (exchange is null)
        {
            return banner is null ? null : BuiltExchange(banner);
        }
        exchange.CommonResponse = null;
        if (banner is { EndTime: 0 })
        {
            exchange.EndTime = 0;
            foreach (var resource in exchange.ExchangeResources)
            {
                resource.EndTime = 0;
            }
        }
        return exchange;
    }

    private GashaGetPointExchangeResponse BuiltExchange(Common.Gasha banner)
    {
        var exchange = new GashaGetPointExchangeResponse
        {
            GashaPointId = banner.GashaPoint.GashaPointId,
            Name = banner.GashaPoint.Name,
            StartTime = banner.StartTime,
            EndTime = banner.GashaPoint.EndTime,
            ExpireReward = replay.Every("/client.api.Gasha/GetPointExchange").OfType<GashaGetPointExchangeResponse>().LastOrDefault(e => e.ExpireReward is not null)?.ExpireReward.Clone(),
        };
        exchange.ExchangeResources.AddRange(banner.PickupIdolCardSkinIds.Select((id, i) => ExchangeEntry(i + 1, ResourceType.IdolCardSkin, id, exchange.EndTime)));
        exchange.ExchangeResources.AddRange(banner.PickupSupportCardIds.Select((id, i) => ExchangeEntry(SupportExchangeOffset + i + 1, ResourceType.SupportCard, id, exchange.EndTime)));
        return exchange;
    }

    private static GashaGetPointExchangeResponse.Types.ExchangeResource ExchangeEntry(int number, ResourceType type, string id, long endTime)
    {
        var entry = new GashaGetPointExchangeResponse.Types.ExchangeResource { Number = number, RequiredQuantity = ExchangePrice, EndTime = endTime };
        entry.Rewards.Add(new Common.Reward { ResourceType = type, ResourceId = id, Quantity = 1 });
        return entry;
    }
}
