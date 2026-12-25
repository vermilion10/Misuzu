using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Handlers;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Road;

public sealed partial class IdolRoad
{
    private const string BestTable = "TowerRankingBest";
    private const string ClearTable = "TowerRankingClear";
    private const string DeckKey = "deck";
    private const int TopCount = 3;

    private static readonly TimeSpan JapanTime = TimeSpan.FromHours(9);
    private static readonly DateTimeOffset FirstSeason = new(2025, 11, 1, 5, 0, 0, JapanTime);

    public static List<TowerRankingSeason> Seasons(DateTimeOffset now)
    {
        var seasons = new List<TowerRankingSeason>();
        for (var start = FirstSeason; start <= now; start = start.AddMonths(3))
        {
            var end = start.AddMonths(3);
            seasons.Insert(0, new TowerRankingSeason
            {
                StartTime = start.ToUnixTimeMilliseconds(),
                EndTime = end.ToUnixTimeMilliseconds(),
                AggregationEndTime = end.AddDays(1).ToUnixTimeMilliseconds(),
                InAggregation = now >= end && now < end.AddDays(1),
            });
        }
        return seasons;
    }

    public TowerGetRankingResponse Ranking(UserTransaction tx, string towerId)
    {
        return new TowerGetRankingResponse { TowerRankingResult = TowerRanking(tx, Season(tx), Tower(towerId)) };
    }

    public TowerGetPastSeasonRankingResponse PastRanking(UserTransaction tx, TowerGetPastSeasonRankingRequest request)
    {
        return new TowerGetPastSeasonRankingResponse { TowerRankingResult = TowerRanking(tx, Season(request.SeasonStartYear, request.SeasonStartMonth), Tower(request.TowerId)) };
    }

    public TowerGetLayerIdolCardRankingTopResponse FloorRankings(UserTransaction tx, TowerGetLayerIdolCardRankingTopRequest request)
    {
        var response = new TowerGetLayerIdolCardRankingTopResponse();
        response.RankingCaches.AddRange(FloorCards(tx, Season(tx), request.TowerId, request.Number));
        return response;
    }

    public TowerGetPastSeasonLayerIdolCardRankingTopResponse PastFloorRankings(UserTransaction tx, TowerGetPastSeasonLayerIdolCardRankingTopRequest request)
    {
        var response = new TowerGetPastSeasonLayerIdolCardRankingTopResponse();
        response.RankingCaches.AddRange(FloorCards(tx, Season(request.SeasonStartYear, request.SeasonStartMonth), request.TowerId, request.Number));
        return response;
    }

    public TowerGetLayerIdolCardRankingResponse CardRanking(UserTransaction tx, TowerGetLayerIdolCardRankingRequest request)
    {
        return new TowerGetLayerIdolCardRankingResponse { TowerRankingResult = CardResult(tx, Season(tx), request.TowerId, request.Number, request.IdolCardId) };
    }

    public TowerGetPastSeasonLayerIdolCardRankingResponse PastCardRanking(UserTransaction tx, TowerGetPastSeasonLayerIdolCardRankingRequest request)
    {
        return new TowerGetPastSeasonLayerIdolCardRankingResponse { TowerRankingResult = CardResult(tx, Season(request.SeasonStartYear, request.SeasonStartMonth), request.TowerId, request.Number, request.IdolCardId) };
    }

    public TowerGetRankingDeckResponse RankingDeck(UserTransaction tx, TowerGetRankingDeckRequest request)
    {
        var response = new TowerGetRankingDeckResponse();
        if (request.PublicUserId == tx.Single<User>().PublicUserId)
        {
            if (Best(tx, Season(tx), request.TowerId, request.Number, request.IdolCardId) is { } best)
            {
                response.Memories.AddRange(best.Memories);
                response.ProduceCardConversions.AddRange(best.ProduceCardConversions);
            }
        }
        else if (replay.FindExact("/client.api.Tower/GetRankingDeck", request) is TowerGetRankingDeckResponse recorded)
        {
            response = recorded.Clone();
            response.CommonResponse = null;
        }
        return response;
    }

    public TowerListLayerPlayerHistoriesResponse Histories(UserTransaction tx, string towerId, int number)
    {
        var tower = Tower(towerId);
        CheckFloor(tower, number);
        var response = new TowerListLayerPlayerHistoriesResponse();
        response.Histories.AddRange(Cards(tx, tower)
            .Select(card => Seasons(tx.Now).Select(s => Best(tx, s.StartTime, tower.Id, number, card, ClearTable)).OfType<Common.TowerLayerHistory>().MaxBy(h => h.Score))
            .OfType<Common.TowerLayerHistory>()
            .OrderByDescending(h => h.PlayTime));
        return response;
    }

    private long HighestScore(UserTransaction tx, Master.Tower tower, int number)
    {
        var season = Season(tx);
        return Cards(tx, tower).Max(card => (long?)Best(tx, season, tower.Id, number, card)?.Score) ?? 0;
    }

    private void KeepDeck(UserTransaction tx, IEnumerable<UserMemory> memories)
    {
        var deck = new Common.TowerLayerHistory();
        deck.Memories.AddRange(memories.Select(m => MessageCopy.ByName(m, new Common.Memory())));
        deck.ProduceCardConversions.AddRange(tx.All<UserProduceCardConversion>().Where(c => c.Enable)
            .Select(c => new Common.ProduceCardConversion { BeforeProduceCardId = c.BeforeProduceCardId, AfterProduceCardId = c.AfterProduceCardId }));
        tx.PutLocal(RunTable, deck, DeckKey);
    }

    private void KeepBest(UserTransaction tx, Master.Tower tower, int number, int stars, long score)
    {
        if (tx.FindLocal<Common.TowerLayerHistory>(RunTable, DeckKey) is not { Memories.Count: > 0 } best)
        {
            return;
        }
        var season = Season(tx);
        var card = best.Memories[0].IdolCardId;
        if (score <= 0)
        {
            return;
        }
        var self = ProfileHandlers.Self(tx, replay, master);
        best.PublicUserId = self.PublicUserId;
        best.UserName = self.Name;
        best.ProducerLevel = self.Level;
        best.ClearRank = stars;
        best.Score = (int)Math.Min(int.MaxValue, score);
        best.PlayTime = tx.Now.ToUnixTimeMilliseconds();
        foreach (var table in stars > 0 ? new[] { BestTable, ClearTable } : [BestTable])
        {
            if (Best(tx, season, tower.Id, number, card, table) is not { } kept || kept.Score < best.Score)
            {
                tx.PutLocal(table, best, season, tower.Id, number, card);
            }
        }
    }

    private static Common.TowerLayerHistory? Best(UserTransaction tx, long season, string towerId, int number, string idolCardId, string table = BestTable)
    {
        return tx.FindLocal<Common.TowerLayerHistory>(table, season, towerId, number, idolCardId);
    }

    private static long Season(UserTransaction tx) => Seasons(tx.Now)[0].StartTime;

    private static long Season(long year, long month)
    {
        return year is < 2000 or > 9000 || month is < 1 or > 12 ? 0 : new DateTimeOffset((int)year, (int)month, 1, 5, 0, 0, JapanTime).ToUnixTimeMilliseconds();
    }

    private List<string> Cards(UserTransaction tx, Master.Tower tower)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        return master.All<Master.IdolCard>().Where(c => c.CharacterId == tower.CharacterId && c.ViewStartTime <= now).Select(c => c.Id).Order(StringComparer.Ordinal).ToList();
    }

    private TowerRankingResult TowerRanking(UserTransaction tx, long season, Master.Tower tower)
    {
        var cards = Cards(tx, tower);
        var score = Enumerable.Range(1, Floors(tower)).Sum(n => cards.Max(card => (long?)Best(tx, season, tower.Id, n, card)?.Score) ?? 0);
        return Merge(tx, [], score);
    }

    private TowerRankingResult CardResult(UserTransaction tx, long season, string towerId, int number, string idolCardId)
    {
        var tower = Tower(towerId);
        CheckFloor(tower, number);
        if (master.Find<Master.IdolCard>(idolCardId)?.CharacterId != tower.CharacterId)
        {
            throw GameErrorException.NotFound($"idol card {idolCardId} on {tower.Id}");
        }
        return Merge(tx, Others(season, tower.Id, number, idolCardId), Best(tx, season, tower.Id, number, idolCardId)?.Score ?? 0);
    }

    private IEnumerable<TowerRankingCache> FloorCards(UserTransaction tx, long season, string towerId, int number)
    {
        var tower = Tower(towerId);
        CheckFloor(tower, number);
        foreach (var card in Cards(tx, tower))
        {
            var result = CardResult(tx, season, tower.Id, number, card);
            var cache = new TowerRankingCache { IdolCardId = card, SelfHighestScore = result.SelfHighestScore, SelfHighestRank = result.SelfHighestRank };
            cache.Ranks.AddRange(result.TowerRanks.Take(TopCount));
            yield return cache;
        }
    }

    private IEnumerable<TowerRank> Others(long season, string towerId, int number, string idolCardId)
    {
        if (season != Data.RecordedSeason)
        {
            return [];
        }
        if (replay.FindExact("/client.api.Tower/GetLayerIdolCardRanking", new TowerGetLayerIdolCardRankingRequest { TowerId = towerId, Number = number, IdolCardId = idolCardId }) is TowerGetLayerIdolCardRankingResponse { TowerRankingResult: { } list })
        {
            return list.TowerRanks;
        }
        return (replay.FindExact("/client.api.Tower/GetLayerIdolCardRankingTop", new TowerGetLayerIdolCardRankingTopRequest { TowerId = towerId, Number = number }) as TowerGetLayerIdolCardRankingTopResponse)?
            .RankingCaches.FirstOrDefault(c => c.IdolCardId == idolCardId)?.Ranks ?? Enumerable.Empty<TowerRank>();
    }

    private TowerRankingResult Merge(UserTransaction tx, IEnumerable<TowerRank> others, long score)
    {
        var me = tx.Single<User>().PublicUserId;
        var ranks = others.Where(r => r.Profile is not null && r.Profile.PublicUserId != me).Select(r => r.Clone()).OrderByDescending(r => r.Score).ToList();
        var result = new TowerRankingResult { SelfHighestScore = score };
        if (score > 0)
        {
            var above = ranks.Count(r => r.Score > score);
            ranks.Insert(above, new TowerRank { Profile = ProfileHandlers.Self(tx, replay, master), Score = score });
            result.SelfRank = above + 1;
            result.SelfHighestRank = above + 1;
        }
        for (var i = 0; i < ranks.Count; i++)
        {
            ranks[i].Rank = i + 1;
        }
        result.TowerRanks.AddRange(ranks.Take(Math.Max(TopCount, Setting.TowerRankingDisplayCount)));
        return result;
    }
}
