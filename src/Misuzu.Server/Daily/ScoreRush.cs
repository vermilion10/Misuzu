using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Definition = Campus.Common.Proto.Client.Api.ProduceTopResponse.Types.ProduceHighScore;
using Rank = Campus.Common.Proto.Client.Api.ProduceHighScoreRankingResponse.Types.Rank;
using UpdateResult = Campus.Common.Proto.Client.Api.ProduceResultResponse.Types.HighScoreUpdateResult;

namespace Misuzu.Server.Daily;

public sealed class ScoreRush
{
    private const string RecordTable = "ScoreRushRecord";
    private const string ReceivedTable = "ScoreRushReceived";
    private const string TotalKey = "total";
    private const string LatestKey = "latest";
    private const int CountedCharacters = 2;
    private const string RankingPath = "/client.api.ProduceHighScore/Ranking";
    private const int ResultCoinQuantity = 700;
    private static readonly TimeSpan OpenPeriod = TimeSpan.FromDays(30);

    private readonly ReplayStore replay;
    private readonly MasterStore master;
    private readonly Common.Event? _event;
    private readonly Definition? _definition;
    private readonly ProduceHighScoreGetResponse? _screen;

    public ScoreRush(ReplayStore replay, MasterStore master)
    {
        this.replay = replay;
        this.master = master;
        _event = replay.Every("/client.api.Home/ListEvent").OfType<HomeListEventResponse>()
            .SelectMany(r => r.Events).LastOrDefault(e => e.EventType == EventType.ProduceHighScore);
        var definition = replay.Every("/client.api.Produce/Top").OfType<ProduceTopResponse>()
            .LastOrDefault(r => r.ProduceHighScore is { EventType: ProduceHighScoreEventType.Rush })?.ProduceHighScore;
        var screen = replay.Every("/client.api.ProduceHighScore/Get").OfType<ProduceHighScoreGetResponse>()
            .LastOrDefault(r => r.ProduceHighScoreEventType == ProduceHighScoreEventType.Rush);
        if (definition is not null && screen is not null)
        {
            var styles = new RushStyles(master, definition.StartTime);
            _definition = styles.Apply(definition);
            _screen = styles.Apply(screen);
        }
    }

    public bool Available => _event is not null && _definition is not null && _screen is not null;

    public string EventId => _event?.EventId ?? "";

    public Definition Open(UserTransaction tx, string characterId, string produceGroupId)
    {
        if (!Available)
        {
            throw GameErrorException.Invalid("no high score rush event was recorded");
        }
        if (!_definition!.CharacterIds.Contains(characterId))
        {
            throw GameErrorException.Invalid($"{characterId} is not in {EventId}");
        }
        if (_definition.ProduceGroupIds.Count > 0 && !_definition.ProduceGroupIds.Contains(produceGroupId))
        {
            throw GameErrorException.Invalid($"{produceGroupId} is not in {EventId}");
        }
        return Extended(tx);
    }

    public ProduceTopResponse Top(UserTransaction tx)
    {
        var response = replay.Find("/client.api.Produce/Top") is ProduceTopResponse recorded ? recorded.Clone() : new ProduceTopResponse();
        response.CommonResponse = null;
        if (Available)
        {
            response.ProduceHighScore = Extended(tx);
            response.ProduceHighScoreCharacterIds.Clear();
            response.ProduceHighScoreCharacterIds.AddRange(_definition!.CharacterIds);
        }
        return response;
    }

    public HomeListEventResponse Events(UserTransaction tx)
    {
        var response = replay.Find("/client.api.Home/ListEvent") is HomeListEventResponse recorded ? recorded.Clone() : new HomeListEventResponse();
        response.CommonResponse = null;
        Keep(tx, response.Events);
        return response;
    }

    public MissionListEventResponse MissionEvents(UserTransaction tx)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        var response = new MissionListEventResponse();
        response.Events.AddRange(Events(tx).Events.Where(e => (e.CloseTime == 0 || e.CloseTime > now)
            && (e.DearnessMissionPanelSheetGroupIds.Count > 0 || e.MissionPanelSheetGroupId.Length > 0 || e.MissionGroupId.Length > 0 || e.MissionDailyReleaseGroupId.Length > 0)));
        return response;
    }

    public void Decorate(UserTransaction tx, HomeEnterResponse response)
    {
        if (!Available)
        {
            return;
        }
        Keep(tx, response.Events);
        foreach (var banner in response.HomeBanners.Where(b => b.LinkType == LinkType.ProduceHighScore && b.LinkId == EventId))
        {
            banner.EndTime = Math.Max(banner.EndTime, End(tx));
        }
    }

    public ProduceHighScoreGetResponse Get(UserTransaction tx, Cards.CoinGacha gacha)
    {
        if (!Available)
        {
            return new ProduceHighScoreGetResponse();
        }
        var response = _screen!.Clone();
        response.CommonResponse = null;
        response.Result = null;
        response.StartupNotifications.Clear();
        response.HighScore = Total(tx);
        response.Rank = Place(tx, "");
        response.ReceivedRewardScore = Received(tx, TotalKey);
        response.Characters.Clear();
        response.Characters.AddRange(Featured(tx).Select(id => Character(_screen.Characters, id)));
        foreach (var character in response.Characters)
        {
            Fill(tx, character);
        }
        if (Box(tx) is { } box)
        {
            response.CoinGasha = gacha.Get(tx, box.Id).CoinGasha;
        }
        response.EndTime = Math.Max(response.EndTime, End(tx));
        response.FixRankTime = response.EndTime;
        response.CloseTime = Math.Max(response.CloseTime, response.EndTime);
        return response;
    }

    public ProduceHighScoreRankingResponse Ranking(UserTransaction tx, string characterId)
    {
        var response = new ProduceHighScoreRankingResponse();
        var own = characterId.Length > 0 ? tx.FindLocal<Rank>(RecordTable, EventId, characterId) ?? new Rank() : new Rank { Score = Total(tx) };
        own.Profile = Handlers.ProfileHandlers.Simple(tx, replay, master);
        response.SelfRank = own;
        if (Total(tx) == 0)
        {
            return response;
        }
        var others = Others(tx, characterId);
        if (own.Score > 0)
        {
            others.Add(own);
        }
        foreach (var entry in others.OrderByDescending(r => r.Score))
        {
            entry.Rank_ = others.Count(r => r.Score > entry.Score) + 1;
            response.Ranks.Add(entry);
        }
        own.Rank_ = Place(tx, characterId);
        response.SelfRank = own.Clone();
        return response;
    }

    public ProduceHighScoreListRankRewardResponse RankRewards(UserTransaction tx)
    {
        var response = replay.Find("/client.api.ProduceHighScore/ListRankReward") is ProduceHighScoreListRankRewardResponse recorded ? recorded.Clone() : new ProduceHighScoreListRankRewardResponse();
        response.CommonResponse = null;
        FillBorders(tx, "", response.RankRewards);
        var recordedCharacters = response.Characters.ToList();
        response.Characters.Clear();
        if (recordedCharacters.Count > 0)
        {
            response.Characters.AddRange(Featured(tx).Select(id => Character(recordedCharacters, id)));
        }
        foreach (var character in response.Characters)
        {
            Fill(tx, character);
            FillBorders(tx, character.CharacterId, character.RankRewards);
        }
        return response;
    }

    private void FillBorders(UserTransaction tx, string characterId, IEnumerable<ProduceHighScoreRankReward> rewards)
    {
        var started = Total(tx) > 0;
        var own = characterId.Length > 0 ? Score(tx, characterId) : Total(tx);
        var scores = Others(tx, characterId).Select(r => r.Score).Append(own).Where(s => s > 0).OrderByDescending(s => s).ToList();
        foreach (var reward in rewards)
        {
            if (!started)
            {
                reward.BorderScore = 0;
            }
            else if (reward.BorderScore > 0 && reward.LowerRank > 0 && scores.Count >= reward.LowerRank && HasRanking(characterId))
            {
                reward.BorderScore = scores[reward.LowerRank - 1];
            }
        }
    }

    private bool HasRanking(string characterId)
    {
        return replay.FindExact(RankingPath, new ProduceHighScoreRankingRequest { CharacterId = characterId }) is ProduceHighScoreRankingResponse { Ranks.Count: > 0 };
    }

    private int PlaceByBorder(string characterId, int score)
    {
        var rows = (replay.Find("/client.api.ProduceHighScore/ListRankReward") as ProduceHighScoreListRankRewardResponse)?
            .Characters.FirstOrDefault(c => c.CharacterId == characterId)?.RankRewards.Where(r => r.BorderScore > 0).OrderBy(r => r.UpperRank).ToList() ?? [];
        return rows.FirstOrDefault(r => score >= r.BorderScore)?.UpperRank ?? rows.Select(r => r.LowerRank).DefaultIfEmpty(0).Max() + 1;
    }

    public Common.CoinGasha? Box(UserTransaction tx)
    {
        if (!Available || _screen!.CoinGasha is not { Id.Length: > 0 } recorded)
        {
            return null;
        }
        var box = recorded.Clone();
        box.TotalDrawCount = 0;
        box.EndTime = Math.Max(box.EndTime, End(tx));
        return box;
    }

    public UpdateResult? Finish(UserTransaction tx, UserProduceProgress progress, ResultGrade grade, string userMemoryId)
    {
        if (progress.ProduceHighScoreId.Length == 0 || !Available || progress.ProduceHighScoreId != EventId)
        {
            return null;
        }
        var characterId = progress.CharacterId;
        var record = tx.FindLocal<Rank>(RecordTable, EventId, characterId) ?? new Rank();
        if (progress.ProduceScore > record.Score)
        {
            record = new Rank { Score = progress.ProduceScore, Grade = grade, IdolCardId = progress.IdolCardId, IdolCardSkinId = progress.IdolCardSkinId, UserMemoryId = userMemoryId };
            tx.PutLocal(RecordTable, record, EventId, characterId);
        }
        tx.PutLocal(RecordTable, new Rank { IdolCardId = progress.IdolCardId }, EventId, LatestKey);
        var total = Total(tx);
        var result = new UpdateResult
        {
            TitleAssetId = _screen!.TitleAssetId,
            CharacterId = characterId,
            HighScore = total,
            Rank = Place(tx, ""),
            CharacterHighScore = record.Score,
            CharacterRank = Place(tx, characterId),
            CharacterCount = Featured(tx).Count,
        };
        Reward(tx, TotalKey, total, _screen.HighScoreRewards, result.HighScoreRewards, result.HighScoreRewardResults);
        Reward(tx, characterId, record.Score, Character(_screen.Characters, characterId).HighScoreRewards, result.CharacterHighScoreRewards, result.CharacterHighScoreRewardResults);
        result.HighScoreRushGoldRewardResults.Add(Grants.Item(tx, _screen.ConsumptionItemId, ResultCoinQuantity + progress.HighScoreGold));
        return result;
    }

    private void Reward(UserTransaction tx, string key, int score, IEnumerable<ProduceHighScoreReward> rewards, ICollection<ProduceResultResponse.Types.HighScoreReward> reached, ICollection<Common.RewardResult> results)
    {
        var received = Received(tx, key);
        var fresh = rewards.Where(r => r.Score > received && r.Score <= score && Grants.CanGrant(r.Reward.ResourceType)).OrderBy(r => r.Score).ToList();
        foreach (var reward in fresh)
        {
            reached.Add(new ProduceResultResponse.Types.HighScoreReward { Score = reward.Score, Reward = reward.Reward.Clone() });
        }
        foreach (var group in fresh.GroupBy(r => (r.Reward.ResourceType, r.Reward.ResourceId)))
        {
            results.Add(Grants.Resource(tx, group.Key.ResourceType, group.Key.ResourceId, group.Sum(r => r.Reward.Quantity)));
        }
        if (score > received)
        {
            tx.PutLocal(ReceivedTable, new Rank { Score = score }, EventId, key);
        }
    }

    private void Fill(UserTransaction tx, ProduceHighScoreCharacter character)
    {
        character.HighScore = Score(tx, character.CharacterId);
        character.Rank = Place(tx, character.CharacterId);
        character.ReceivedRewardScore = Received(tx, character.CharacterId);
    }

    private List<string> Featured(UserTransaction tx)
    {
        var best = _definition!.CharacterIds.Where(id => Score(tx, id) > 0).OrderByDescending(id => Score(tx, id)).Take(CountedCharacters).ToList();
        if (tx.FindLocal<Rank>(RecordTable, EventId, LatestKey) is { } latest && master.Find<Campus.Common.Proto.Client.Master.IdolCard>(latest.IdolCardId)?.CharacterId is { } played && !best.Contains(played))
        {
            best.Add(played);
        }
        foreach (var id in _screen!.Characters.Select(c => c.CharacterId).Where(id => !best.Contains(id)).ToList())
        {
            if (best.Count < CountedCharacters)
            {
                best.Add(id);
            }
        }
        return best;
    }

    private static ProduceHighScoreCharacter Character(IReadOnlyList<ProduceHighScoreCharacter> recorded, string characterId)
    {
        if (recorded.FirstOrDefault(c => c.CharacterId == characterId) is { } own)
        {
            return own.Clone();
        }
        var character = recorded.MinBy(c => c.RankRewards.Sum(r => r.Rewards.Count))!.Clone();
        character.CharacterId = characterId;
        foreach (var reward in character.RankRewards)
        {
            reward.BorderScore = 0;
        }
        return character;
    }

    private int Score(UserTransaction tx, string characterId) => tx.FindLocal<Rank>(RecordTable, EventId, characterId)?.Score ?? 0;

    private int Total(UserTransaction tx) => _definition!.CharacterIds.Select(id => Score(tx, id)).OrderDescending().Take(CountedCharacters).Sum();

    private int Received(UserTransaction tx, string key) => tx.FindLocal<Rank>(ReceivedTable, EventId, key)?.Score ?? 0;

    private int Place(UserTransaction tx, string characterId)
    {
        var score = characterId.Length > 0 ? Score(tx, characterId) : Total(tx);
        if (score > 0 && characterId.Length > 0 && !HasRanking(characterId))
        {
            return PlaceByBorder(characterId, score);
        }
        return score == 0 ? 0 : Others(tx, characterId).Count(r => r.Score > score) + 1;
    }

    private List<Rank> Others(UserTransaction tx, string characterId)
    {
        var self = tx.Single<User>().PublicUserId;
        var recorded = replay.FindExact(RankingPath, new ProduceHighScoreRankingRequest { CharacterId = characterId }) as ProduceHighScoreRankingResponse;
        var selfIds = new HashSet<string>(StringComparer.Ordinal) { self, recorded?.SelfRank?.Profile?.PublicUserId ?? self };
        return recorded?.Ranks.Where(r => !selfIds.Contains(r.Profile?.PublicUserId ?? "")).Select(r => r.Clone()).ToList() ?? [];
    }

    private void Keep(UserTransaction tx, IList<Common.Event> events)
    {
        if (!Available)
        {
            return;
        }
        var row = events.FirstOrDefault(e => e.EventType == EventType.ProduceHighScore && e.EventId == EventId);
        if (row is null)
        {
            row = _event!.Clone();
            events.Insert(0, row);
        }
        row.EndTime = Math.Max(row.EndTime, End(tx));
        row.FixRankTime = row.EndTime;
        row.CloseTime = Math.Max(row.CloseTime, row.EndTime);
    }

    private Definition Extended(UserTransaction tx)
    {
        var definition = _definition!.Clone();
        definition.EndTime = Math.Max(definition.EndTime, End(tx));
        return definition;
    }

    private static long End(UserTransaction tx) => new DateTimeOffset(tx.Now.UtcDateTime.Date + OpenPeriod, TimeSpan.Zero).ToUnixTimeMilliseconds();
}
