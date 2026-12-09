using System.Text.RegularExpressions;

namespace Misuzu.Server.Produce;

public sealed partial class TriggerCondition
{
    private static readonly Dictionary<string, TriggerCondition> Cache = new(StringComparer.Ordinal);
    private static readonly object CacheLock = new();

    private TriggerCondition(string id)
    {
        Id = id;
        var body = id.StartsWith("p_trigger-", StringComparison.Ordinal) ? id["p_trigger-".Length..] : id;
        var mode = ModePattern().Match(body);
        if (mode.Success)
        {
            Mode = mode.Groups[1].Value;
            body = body[..mode.Index];
        }
        var stat = StatPattern().Match(body);
        if (stat.Success)
        {
            Stat = stat.Groups[1].Value;
            Min = int.Parse(stat.Groups[2].Value);
            Max = int.Parse(stat.Groups[3].Value);
            body = body[..stat.Index];
        }
        var lesson = LessonPattern().Match(body);
        if (lesson.Success)
        {
            Lesson = lesson.Groups[1].Value;
        }
        var search = SearchPattern().Match(body);
        if (search.Success)
        {
            CardSearchId = search.Groups[1].Value;
        }
    }

    public string Id { get; }

    public string? Mode { get; }

    public string? Stat { get; }

    public int Min { get; }

    public int Max { get; }

    public string? Lesson { get; }

    public string? CardSearchId { get; }

    public static TriggerCondition Parse(string id)
    {
        lock (CacheLock)
        {
            if (!Cache.TryGetValue(id, out var condition))
            {
                Cache[id] = condition = new TriggerCondition(id);
            }
            return condition;
        }
    }

    public bool InRange(long value)
    {
        return (Min == 0 || value >= Min) && (Max == 0 || value <= Max);
    }

    [GeneratedRegex(@"-for_([a-z_]+)$")]
    private static partial Regex ModePattern();

    [GeneratedRegex(@"-(vocal|dance|visual|produce_point|produce_card_count|stamina_ratio|produce_card_search_count-p_card_search-[a-z_-]+?)-(\d{4})_(\d{4})$")]
    private static partial Regex StatPattern();

    [GeneratedRegex(@"-(lesson(?:_(?:vocal|dance|visual))?(?:_(?:sp|normal|hard))?)$")]
    private static partial Regex LessonPattern();

    [GeneratedRegex(@"(p_card_search-[a-z0-9_-]+)$")]
    private static partial Regex SearchPattern();
}
