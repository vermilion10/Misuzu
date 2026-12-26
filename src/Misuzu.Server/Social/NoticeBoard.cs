using System.Net;
using System.Security.Cryptography;
using System.Text;
using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Misuzu.Server.Cards;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Social;

public sealed class NoticeBoard(ReplayStore replay, MasterStore master, Gacha gacha, string baseUrl)
{
    public const string PathPrefix = "/notice/";
    private const string PageName = "/index.html";
    private const string DefaultTitle = "お知らせ";

    private readonly Dictionary<string, NoticeInfo> recorded = replay.Every("/client.api.Notice/Get").OfType<NoticeGetResponse>()
        .Where(r => r.Info is not null)
        .GroupBy(r => r.Info.Id, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g =>
        {
            var info = g.Last().Info.Clone();
            info.IsNew = false;
            info.Noti = false;
            return info;
        }, StringComparer.Ordinal);

    public IEnumerable<NoticeInfo> Recorded => recorded.Values.OrderByDescending(i => i.StartTime).Select(i => i.Clone());

    public NoticeInfo Get(string id, DateTimeOffset now)
    {
        if (recorded.TryGetValue(id, out var info))
        {
            return info.Clone();
        }
        var banners = gacha.NoticeBanners(id, now);
        var version = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Page(id, now))))[..16];
        return new NoticeInfo
        {
            Id = id,
            Title = Title(banners),
            Category = NoticeCategory.Info,
            Type = banners.Count > 0 ? NoticeType.Gasha : NoticeType.Information,
            StartTime = banners.Count > 0 ? banners.Min(b => b.StartTime) : now.ToUnixTimeMilliseconds(),
            DetailUrl = $"{baseUrl}{PathPrefix}{Uri.EscapeDataString(id)}{PageName}?_cb={version}",
        };
    }

    public async Task Handle(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "";
        if (!HttpMethods.IsGet(context.Request.Method) || !path.StartsWith(PathPrefix, StringComparison.Ordinal) || !path.EndsWith(PageName, StringComparison.Ordinal)
            || path.Length <= PathPrefix.Length + PageName.Length)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync(Page(path[PathPrefix.Length..^PageName.Length], DateTimeOffset.UtcNow));
    }

    public string Page(string id, DateTimeOffset now)
    {
        var banners = gacha.NoticeBanners(id, now);
        var html = new StringBuilder("<html lang=\"ja\"><head>\n<meta charset=\"utf-8\"/>\n");
        if (recorded.Values.Select(i => i.DetailUrl).LastOrDefault(u => u.Length > 0) is { } known && Uri.TryCreate(known, UriKind.Absolute, out var uri))
        {
            html.Append($"<link rel=\"stylesheet\" href=\"{uri.GetLeftPart(UriPartial.Authority)}/html/css/common.css\"/>\n");
        }
        html.Append($"<title>{DefaultTitle}</title>\n</head>\n<body>\n<main>\n");
        if (banners.Count == 0)
        {
            html.Append("<section>\n<p class=\"mt_16\">このお知らせの内容は記録されていません。</p>\n</section>\n");
        }
        foreach (var banner in banners)
        {
            Banner(html, banner, now);
        }
        return html.Append("</main>\n</body></html>\n").ToString();
    }

    private void Banner(StringBuilder html, Common.Gasha banner, DateTimeOffset now)
    {
        html.Append($"<section>\n<h3>{Encode(Title([banner]))}</h3>\n");
        foreach (var line in gacha.Precaution(banner.Id, now).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            html.Append($"<p class=\"mt_16\">{Encode(line)}</p>\n");
        }
        html.Append("</section>\n");
        if (banner.GashaPoint is { } point && gacha.Exchange(point.GashaPointId, now) is { } exchange)
        {
            var rows = exchange.ExchangeResources.Where(r => r.Rewards.Count > 0).Select(r => (Name(r.Rewards[0]), r.RequiredQuantity.ToString()));
            Table(html, "交換対象", "必要Pt", rows);
            return;
        }
        var cards = banner.PickupIdolCardSkinIds.Select(id => new Common.Reward { ResourceType = ResourceType.IdolCardSkin, ResourceId = id })
            .Concat(banner.PickupSupportCardIds.Select(id => new Common.Reward { ResourceType = ResourceType.SupportCard, ResourceId = id }));
        Table(html, "出現するSSR", null, cards.Select(c => (Name(c), "")));
    }

    private static void Table(StringBuilder html, string title, string? value, IEnumerable<(string Name, string Value)> rows)
    {
        var lines = rows.ToList();
        if (lines.Count == 0)
        {
            return;
        }
        html.Append($"<section>\n<h3>{title}</h3>\n<table class=\"{(value is null ? "table2" : "table1")} mt_24\"><tbody>\n");
        html.Append(value is null ? "<tr><th>名前</th></tr>\n" : $"<tr><th>名前</th><th>{value}</th></tr>\n");
        foreach (var (name, amount) in lines)
        {
            html.Append(value is null ? $"<tr><td>{Encode(name)}</td></tr>\n" : $"<tr><td>{Encode(name)}</td><td>{amount}</td></tr>\n");
        }
        html.Append("</tbody></table>\n</section>\n");
    }

    private string Name(Common.Reward reward)
    {
        if (reward.ResourceType == ResourceType.SupportCard)
        {
            return master.Find<Master.SupportCard>(reward.ResourceId)?.Name ?? reward.ResourceId;
        }
        var card = master.Find<Master.IdolCardSkin>(reward.ResourceId) is { } skin ? master.Find<Master.IdolCard>(skin.IdolCardId) : null;
        if (card is null)
        {
            return reward.ResourceId;
        }
        var character = master.Find<Master.Character>(card.CharacterId);
        return $"【{card.Name}】{character?.LastName} {character?.FirstName}".TrimEnd();
    }

    private static string Title(IReadOnlyList<Common.Gasha> banners)
    {
        var name = banners.Select(b => b.Name).FirstOrDefault(n => n.Length > 0) ?? DefaultTitle;
        return name.Replace("\\n", " ").Replace('\n', ' ');
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
