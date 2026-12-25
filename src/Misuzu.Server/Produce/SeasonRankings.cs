using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Handlers;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public sealed class SeasonRankings(MasterStore master, ReplayStore replay)
{
    private const string TopPath = "/client.api.ProduceSeason/RankingTop";
    private const int TopCount = 3;

    public ProduceSeasonRankingTopResponse Top(UserTransaction tx, ProduceSeasonRankingTopRequest request)
    {
        var recorded = (replay.FindExact(TopPath, request) as ProduceSeasonRankingTopResponse)?.Rankings.ToDictionary(r => r.IdolCardId, StringComparer.Ordinal) ?? [];
        var response = new ProduceSeasonRankingTopResponse();
        response.Rankings.AddRange(Cards(tx, request.CharacterId).Select(card =>
        {
            var (ranks, self) = Merge(recorded.GetValueOrDefault(card)?.TopRanks, Own(tx, request.ProduceGroupId, card));
            var ranking = new ProduceSeasonRanking { IdolCardId = card };
            if (self.Score > 0)
            {
                ranking.SelfRank = self;
            }
            ranking.TopRanks.AddRange(ranks.Take(TopCount));
            return ranking;
        }));
        return response;
    }

    public ProduceSeasonRankingResponse Ranking(UserTransaction tx, ProduceSeasonRankingRequest request)
    {
        var characterId = master.Find<Master.IdolCard>(request.IdolCardId)?.CharacterId ?? throw GameErrorException.NotFound($"idol card {request.IdolCardId}");
        var recorded = (replay.FindExact(TopPath, new ProduceSeasonRankingTopRequest { ProduceGroupId = request.ProduceGroupId, CharacterId = characterId }) as ProduceSeasonRankingTopResponse)?
            .Rankings.FirstOrDefault(r => r.IdolCardId == request.IdolCardId);
        var (ranks, self) = Merge(recorded?.TopRanks, Own(tx, request.ProduceGroupId, request.IdolCardId));
        var response = new ProduceSeasonRankingResponse { SelfRank = self };
        response.Ranks.AddRange(ranks);
        return response;
    }

    public ProduceSeasonRankingTopHistoryResponse TopHistory(UserTransaction tx, ProduceSeasonRankingTopHistoryRequest request)
    {
        var response = new ProduceSeasonRankingTopHistoryResponse();
        response.Rankings.AddRange(Cards(tx, request.CharacterId).Select(card => new ProduceSeasonRanking { IdolCardId = card }));
        return response;
    }

    private static (List<ProduceSeasonRank> Ranks, ProduceSeasonRank Self) Merge(IEnumerable<ProduceSeasonRank>? recorded, ProduceSeasonRank? own)
    {
        var others = (recorded ?? []).Where(r => r.Profile is not null && r.Profile.PublicUserId != own?.Profile.PublicUserId).Select(r => r.Clone()).OrderByDescending(r => r.Score).ToList();
        if (own is null)
        {
            return (others, new ProduceSeasonRank());
        }
        var above = others.Count(r => r.Score > own.Score);
        others.Insert(above, own);
        for (var i = 0; i < others.Count; i++)
        {
            others[i].Rank = i + 1;
        }
        return (others, own.Clone());
    }

    private ProduceSeasonRank? Own(UserTransaction tx, string produceGroupId, string idolCardId)
    {
        var group = master.Find<Master.ProduceGroup>(produceGroupId) ?? throw GameErrorException.NotFound($"produce group {produceGroupId}");
        var best = tx.All<UserProduceIdolCard>().Where(r => r.IdolCardId == idolCardId && group.ProduceIds.Contains(r.ProduceId)).MaxBy(r => r.SeasonHighestScore);
        if (best is null || best.SeasonHighestScore <= 0)
        {
            return null;
        }
        return new ProduceSeasonRank
        {
            Profile = ProfileHandlers.Simple(tx, replay, master),
            Score = best.SeasonHighestScore,
            Grade = master.All<Master.ProduceGrade>().Where(g => g.ProduceGroupId == group.Id && g.Threshold <= best.SeasonHighestScore).MaxBy(g => g.Threshold)?.Grade ?? ResultGrade.F,
            UserMemoryId = ProduceHistories.All(tx).Where(h => h.IdolCardId == idolCardId && h.ProduceId == best.ProduceId && h.Score == best.SeasonHighestScore && h.Memory is not null).Select(h => h.Memory.UserMemoryId).LastOrDefault(""),
        };
    }

    private IEnumerable<string> Cards(UserTransaction tx, string characterId)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        return master.All<Master.IdolCard>().Where(c => c.CharacterId == characterId && c.ViewStartTime <= now).OrderBy(c => c.Id, StringComparer.Ordinal).Select(c => c.Id);
    }
}
