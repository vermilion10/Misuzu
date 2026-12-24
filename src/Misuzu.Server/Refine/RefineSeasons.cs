using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;
using Season = Campus.Common.Proto.Client.Api.RefineTopResponse.Types.Refine;

namespace Misuzu.Server.Refine;

public sealed class RefineSeasons
{
    private const string TopPath = "/client.api.Refine/Top";
    private const string AuditionStartPath = "/client.api.Refine/StepAuditionStart";
    private const string SettingPrefix = "refine_setting-";
    private static readonly long Margin = (long)TimeSpan.FromDays(7).TotalMilliseconds;
    private static readonly long Extension = (long)TimeSpan.FromDays(28).TotalMilliseconds;

    private readonly MasterStore _master;
    private readonly Dictionary<string, Season> _seasons = new(StringComparer.Ordinal);

    public RefineSeasons(MasterStore master, ReplayStore replay)
    {
        _master = master;
        foreach (var season in replay.Every(TopPath).OfType<RefineTopResponse>().SelectMany(r => r.Refines))
        {
            _seasons[season.RefineId] = season;
        }
        var situations = replay.Every(AuditionStartPath).OfType<RefineStepAuditionStartResponse>()
            .SelectMany(r => r.CommonResponse?.UpdatedData?.UserRefineProgressSectionStepList ?? [])
            .Select(s => s.AuditionExamContestSituation).OfType<ExamContestSituation>().ToList();
        var recorded = situations.LastOrDefault(s => s.MasterHash == master.Version) ?? situations.LastOrDefault();
        AppVersion = recorded?.AppVersion ?? "";
        MasterVersion = recorded?.MasterVersion ?? "";
    }

    public string AppVersion { get; }

    public string MasterVersion { get; }

    public IEnumerable<Season> Open(DateTimeOffset now)
    {
        return _seasons.Values.OrderBy(s => s.Order).Select(s => Extend(s, now.ToUnixTimeMilliseconds()));
    }

    public Season? Find(string refineId, DateTimeOffset now)
    {
        return _seasons.TryGetValue(refineId, out var season) ? Extend(season, now.ToUnixTimeMilliseconds()) : null;
    }

    public Season Get(string refineId, DateTimeOffset now)
    {
        return Find(refineId, now) ?? throw GameErrorException.NotFound($"refine {refineId}");
    }

    public Master.RefineSetting Setting(Season season) => _master.Get<Master.RefineSetting>(season.RefineSettingId);

    public static string ContentKey(Season season)
    {
        return season.RefineSettingId.StartsWith(SettingPrefix, StringComparison.Ordinal) ? season.RefineSettingId[SettingPrefix.Length..] : season.RefineSettingId;
    }

    public void Decorate(HomeEnterResponse response, DateTimeOffset now)
    {
        if (_seasons.Count == 0)
        {
            return;
        }
        response.Refines.Clear();
        response.Refines.AddRange(Open(now).Select(s => new Campus.Common.Proto.Client.Api.Common.Refine
        {
            RefineId = s.RefineId,
            RefineName = s.Name,
            MissionGroupId = s.MissionGroupId,
            StartTime = s.StartTime,
            EndTime = s.EndTime,
            CloseTime = s.CloseTime,
        }));
    }

    private static Season Extend(Season recorded, long now)
    {
        var season = recorded.Clone();
        season.Characters.Clear();
        var missing = now + Margin - season.EndTime;
        if (missing > 0)
        {
            var added = (missing + Extension - 1) / Extension * Extension;
            season.EndTime += added;
            season.CloseTime += added;
        }
        return season;
    }
}
