using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Daily;

public sealed class Trails
{
    private const string Table = "Trail";
    private const string TopPath = "/client.api.Trail/Top";

    private readonly Missions _missions;
    private readonly List<TrailListNotificationResponse.Types.CharacterNoti> _characters;
    private readonly Dictionary<string, TrailTopResponse> _trails = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TrailTopResponse> _starts = new(StringComparer.Ordinal);

    public Trails(MasterStore master, ReplayStore replay, Missions missions)
    {
        _missions = missions;
        _characters = replay.Every("/client.api.Trail/ListNotification").OfType<TrailListNotificationResponse>().LastOrDefault()?.CharacterNotis.ToList() ?? [];
        var recorded = replay.Every(TopPath).OfType<TrailTopResponse>().Where(t => t.TrailId.Length > 0).GroupBy(t => t.TrailId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var template = recorded.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => r.Value).FirstOrDefault();
        foreach (var character in _characters)
        {
            var source = recorded.GetValueOrDefault(character.TrailId) ?? template;
            if (source is null || master.Find<Master.Character>(character.CharacterId) is not { } idol)
            {
                continue;
            }
            var trail = source.Clone();
            if (source.TrailId != character.TrailId)
            {
                Rewrite(trail, character, idol, master.Get<Master.Character>(source.CharacterId));
            }
            _starts[character.TrailId] = State(trail);
            trail.CommonResponse = null;
            trail.SquareNumber = 0;
            trail.BeforeSquareNumber = 0;
            trail.AfterSquareNumber = 0;
            trail.IsFirstView = false;
            trail.MissionResults.Clear();
            trail.SquareRewards.Clear();
            foreach (var mission in trail.Missions)
            {
                mission.Progress = 0;
            }
            _trails[character.TrailId] = trail;
        }
    }

    public void Count(UserTransaction tx)
    {
        if (tx.MissionEvents.Count == 0)
        {
            return;
        }
        foreach (var (id, trail) in _trails)
        {
            TrailTopResponse? state = null;
            foreach (var mission in trail.Missions)
            {
                var amount = tx.MissionEvents.Where(e => e.Type == mission.MissionType && mission.TargetIds3.Any(e.Ids3.Contains)).Sum(e => e.Amount);
                if (amount <= 0)
                {
                    continue;
                }
                state ??= Load(tx, id);
                Mission(state, mission.TrailMissionNumber).Progress += amount;
            }
            if (state is not null)
            {
                tx.PutLocal(Table, state, id);
            }
        }
    }

    public TrailTopResponse Top(UserTransaction tx, string trailId)
    {
        var trail = _trails.GetValueOrDefault(trailId)?.Clone() ?? throw GameErrorException.NotFound($"trail {trailId}");
        var stored = tx.FindLocal<TrailTopResponse>(Table, trailId);
        var state = stored ?? Load(tx, trailId);
        var last = trail.Squares.Count == 0 ? 0 : trail.Squares.Max(s => s.Number);
        var before = state.SquareNumber;
        var steps = 0L;
        foreach (var mission in trail.Missions)
        {
            mission.Progress = Mission(state, mission.TrailMissionNumber).Progress;
            var completions = Fresh(state, mission);
            if (completions <= 0)
            {
                continue;
            }
            Used(state, mission.TrailMissionNumber).CompletionCount += (int)completions;
            if (before < last)
            {
                steps += completions * mission.AdvanceCount;
                trail.MissionResults.Add(new TrailTopResponse.Types.MissionResult { TrailMissionNumber = mission.TrailMissionNumber, CompletionCount = (int)completions });
            }
        }
        state.SquareNumber = (int)Math.Min(last, before + steps);
        trail.SquareNumber = state.SquareNumber;
        trail.BeforeSquareNumber = before;
        trail.AfterSquareNumber = state.SquareNumber;
        foreach (var reward in trail.Squares.Where(s => s.Number > before && s.Number <= state.SquareNumber).OrderBy(s => s.Number).SelectMany(s => s.Rewards))
        {
            trail.SquareRewards.Add(_missions.GrantReward(tx, reward));
        }
        trail.IsFirstView = !state.IsNewSquareView;
        state.IsNewSquareView = true;
        tx.PutLocal(Table, state, trailId);
        return trail;
    }

    public TrailListNotificationResponse Notifications(UserTransaction tx)
    {
        var response = new TrailListNotificationResponse();
        foreach (var character in _characters.Where(c => _trails.ContainsKey(c.TrailId)))
        {
            var trail = _trails[character.TrailId];
            var state = Load(tx, character.TrailId);
            var finished = state.SquareNumber >= trail.Squares.Max(s => s.Number);
            var noti = character.Clone();
            noti.IsFeatureRewardsReceived = finished;
            noti.MissionNoti = !finished && trail.Missions.Any(m => Fresh(state, m) > 0);
            response.CharacterNotis.Add(noti);
        }
        return response;
    }

    private TrailTopResponse Load(UserTransaction tx, string trailId) => tx.FindLocal<TrailTopResponse>(Table, trailId) ?? _starts[trailId].Clone();

    private static long Fresh(TrailTopResponse state, TrailTopResponse.Types.Mission mission)
    {
        return Mission(state, mission.TrailMissionNumber).Progress / Math.Max(1, mission.Threshold) - Used(state, mission.TrailMissionNumber).CompletionCount;
    }

    private static TrailTopResponse.Types.Mission Mission(TrailTopResponse state, int number)
    {
        if (state.Missions.FirstOrDefault(m => m.TrailMissionNumber == number) is { } mission)
        {
            return mission;
        }
        mission = new TrailTopResponse.Types.Mission { TrailMissionNumber = number };
        state.Missions.Add(mission);
        return mission;
    }

    private static TrailTopResponse.Types.MissionResult Used(TrailTopResponse state, int number)
    {
        if (state.MissionResults.FirstOrDefault(m => m.TrailMissionNumber == number) is { } used)
        {
            return used;
        }
        used = new TrailTopResponse.Types.MissionResult { TrailMissionNumber = number };
        state.MissionResults.Add(used);
        return used;
    }

    private static TrailTopResponse State(TrailTopResponse trail)
    {
        var state = new TrailTopResponse { SquareNumber = trail.SquareNumber, IsNewSquareView = trail.SquareNumber > 0 };
        foreach (var mission in trail.Missions)
        {
            Mission(state, mission.TrailMissionNumber).Progress = mission.Progress;
            Used(state, mission.TrailMissionNumber).CompletionCount = (int)(mission.Progress / Math.Max(1, mission.Threshold));
        }
        return state;
    }

    private static void Rewrite(TrailTopResponse trail, TrailListNotificationResponse.Types.CharacterNoti character, Master.Character idol, Master.Character source)
    {
        trail.TrailId = character.TrailId;
        trail.CharacterId = idol.Id;
        trail.Name = trail.Name.Replace(source.LastName + source.FirstName, idol.LastName + idol.FirstName);
        trail.TitleAssetId = $"img_general_event_trail_{character.TrailId[..character.TrailId.LastIndexOf('-')]}-logo";
        trail.SquareNumber = 0;
        foreach (var mission in trail.Missions)
        {
            mission.Name = mission.Name.Replace($"{source.LastName} {source.FirstName}", $"{idol.LastName} {idol.FirstName}");
            mission.Progress = 0;
            mission.TargetIds3.Clear();
            mission.TargetIds3.Add(idol.Id);
        }
        var goal = trail.Squares.MaxBy(s => s.Number);
        if (goal is not null)
        {
            goal.RelatedStoryEventId = "";
            goal.Rewards.Clear();
            goal.Rewards.AddRange(character.FeatureRewards.Select(r => r.Clone()));
        }
    }
}
