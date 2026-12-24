using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Handlers;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;
using Rank = Campus.Common.Proto.Client.Api.RefineRankingResponse.Types.Rank;

namespace Misuzu.Server.Refine;

public sealed class RefineRecords(MasterStore master, ReplayStore replay, RefineSeasons seasons)
{
    private const string Table = "RefineHistory";
    private const string HistoryPath = "/client.api.Refine/History";
    private const string RankingPath = "/client.api.Refine/Ranking";
    private const int GradeBase = 11;
    private const int SectionScoreDivisor = 100;

    public RefineTopResponse Top(UserTransaction tx)
    {
        var response = new RefineTopResponse();
        foreach (var season in seasons.Open(tx.Now))
        {
            foreach (var characterId in master.All<Master.Character>().Select(c => c.Id).Order(StringComparer.Ordinal))
            {
                if (Best(tx, season.RefineId, characterId) is { } best)
                {
                    season.Characters.Add(new RefineTopResponse.Types.Character { CharacterId = characterId, RefineGradeType = best.RefineGradeType, GradeNumber = best.GradeNumber, RefineScore = best.RefineScore });
                }
            }
            response.Refines.Add(season);
        }
        return response;
    }

    public RefineResultResponse Result(RefineRun run)
    {
        var tx = run.Transaction;
        var p = run.Progress;
        var response = new RefineResultResponse();
        var history = new RefineHistory
        {
            RefineId = p.RefineId,
            RefineName = p.RefineName,
            HalfSectionNumber = p.HalfSectionNumber,
            ClearedTime = tx.Now.ToUnixTimeMilliseconds(),
            ProducerLevel = p.ProducerLevel,
            IdolCardId = p.IdolCardId,
            IdolCardSkinId = p.IdolCardSkinId,
            LevelLimitRank = p.IdolCardLevelLimitRank,
            PotentialRank = p.IdolCardPotentialRank,
            IsPrimaStella = p.IsPrimaStella,
            VocalPermil = p.VocalPermil,
            DancePermil = p.DancePermil,
            VisualPermil = p.VisualPermil,
            MaxStamina = p.MaxStamina,
        };
        history.ProduceCards.AddRange(run.Deck().Select(RefineRun.Card));
        history.ProduceItemIds.AddRange(p.ProduceItems.Select(i => i.ProduceItemId));
        history.RefineParkIds.AddRange(p.RefineParkIds);
        var cleared = 0;
        foreach (var step in tx.All<UserRefineProgressSectionStep>().Where(s => s.AuditionRank > 0).OrderBy(s => s.SectionNumber))
        {
            var score = (int)((step.AuditionScore + SectionScoreDivisor - 1L) / SectionScoreDivisor);
            cleared += RefineAuditions.Passed(master, step, step.AuditionRank) ? 1 : 0;
            history.RefineScore += score;
            history.Sections.Add(new RefineHistory.Types.Section { SectionNumber = step.SectionNumber, AuditionRank = step.AuditionRank, AuditionScore = step.AuditionScore, RefineScore = score, ExamContestSituation = step.AuditionExamContestSituation });
            response.Sections.Add(new RefineResultResponse.Types.Section { AuditionScore = step.AuditionScore, RefineScore = score });
        }
        response.RefineScore = history.RefineScore;
        if (cleared == 0)
        {
            return response;
        }
        response.RefineGradeType = history.RefineGradeType = RefineGradeType.Class;
        response.GradeNumber = history.GradeNumber = GradeBase - cleared;
        response.IsNewRankingScore = Best(tx, p.RefineId, p.CharacterId) is not { } best || IsBetter(history.GradeNumber, history.RefineScore, best.GradeNumber, best.RefineScore);
        if (response.IsNewRankingScore)
        {
            tx.PutLocal(Table, history, p.RefineId, p.CharacterId);
        }
        tx.MissionRefresh = true;
        return response;
    }

    public RefineHistoryResponse History(UserTransaction tx, RefineHistoryRequest request)
    {
        var publicUserId = tx.Single<User>().PublicUserId;
        if (request.IsSelf || request.PublicUserId.Length == 0 || request.PublicUserId == publicUserId)
        {
            return new RefineHistoryResponse
            {
                RefineHistory = Best(tx, request.RefineId, request.CharacterId) ?? throw Missing(request),
            };
        }
        if (replay.FindExact(HistoryPath, request) is RefineHistoryResponse recorded)
        {
            return new RefineHistoryResponse { RefineHistory = recorded.RefineHistory?.Clone(), Profile = recorded.Profile?.Clone() };
        }
        var rank = Recorded(request.RefineId, request.CharacterId)?.Ranks.FirstOrDefault(r => r.Profile?.PublicUserId == request.PublicUserId) ?? throw Missing(request);
        return new RefineHistoryResponse { RefineHistory = Header(request.RefineId, rank), Profile = rank.Profile.Clone() };
    }

    public RefineRankingResponse Ranking(UserTransaction tx, RefineRankingRequest request)
    {
        _ = seasons.Get(request.RefineId, tx.Now);
        _ = master.Find<Master.Character>(request.CharacterId) ?? throw GameErrorException.NotFound($"character {request.CharacterId}");
        var setting = master.All<Master.Setting>().First();
        var recorded = Recorded(request.RefineId, request.CharacterId);
        var self = new Rank { Profile = ProfileHandlers.Simple(tx, replay, master) };
        var ranks = (recorded?.Ranks ?? []).Where(r => r.Profile?.PublicUserId != self.Profile.PublicUserId).Select(r => r.Clone()).ToList();
        var response = new RefineRankingResponse { SelfRank = self };
        if (Best(tx, request.RefineId, request.CharacterId) is { } best)
        {
            self.RefineGradeType = best.RefineGradeType;
            self.GradeNumber = best.GradeNumber;
            self.RefineScore = best.RefineScore;
            self.IdolCardId = best.IdolCardId;
            self.IdolCardSkinId = best.IdolCardSkinId;
            var above = ranks.Count(r => !IsBetter(best.GradeNumber, best.RefineScore, r.GradeNumber, r.RefineScore));
            if (above < ranks.Count || ranks.Count < setting.RefineRankingDisplayCount)
            {
                ranks.Insert(above, self);
                self.Rank_ = above + 1;
            }
            else if (recorded?.SelfRank is { Rank_: > 0 } known && known.GradeNumber == best.GradeNumber && known.RefineScore == best.RefineScore)
            {
                self.Rank_ = known.Rank_;
            }
            else
            {
                self.Rank_ = EstimateRank(best.RefineScore, ranks[^1].RefineScore, ranks.Count, setting.RefineRankingRankLimit);
            }
        }
        response.Ranks.AddRange(ranks.Take(setting.RefineRankingDisplayCount).Select((r, i) =>
        {
            var row = r.Clone();
            row.Rank_ = i + 1;
            return row;
        }));
        return response;
    }

    public static long BestCleared(UserTransaction tx, MasterStore master, Master.Mission mission)
    {
        return tx.AllLocal<RefineHistory>(Table)
            .Where(h => mission.TargetIds1.Count == 0 || mission.TargetIds1.Contains(h.RefineId))
            .Where(h => master.Find<Master.IdolCard>(h.IdolCardId) is { } card
                && (mission.TargetIds2.Count == 0 || mission.TargetIds2.Contains(card.CharacterId))
                && (mission.TargetIds3.Count == 0 || mission.TargetIds3.Contains(card.PlanType.ToString())))
            .Select(h => (long)(GradeBase - h.GradeNumber)).DefaultIfEmpty(0).Max();
    }

    private RefineHistory? Best(UserTransaction tx, string refineId, string characterId)
    {
        var stored = tx.FindLocal<RefineHistory>(Table, refineId, characterId);
        var recorded = (replay.FindExact(HistoryPath, new RefineHistoryRequest { RefineId = refineId, CharacterId = characterId, IsSelf = true }) as RefineHistoryResponse)?.RefineHistory
            ?? (Recorded(refineId, characterId)?.SelfRank is { GradeNumber: > 0 } rank ? Header(refineId, rank) : null);
        if (stored is null || recorded is not null && IsBetter(recorded.GradeNumber, recorded.RefineScore, stored.GradeNumber, stored.RefineScore))
        {
            return recorded?.Clone();
        }
        return stored;
    }

    private RefineRankingResponse? Recorded(string refineId, string characterId)
    {
        return replay.FindExact(RankingPath, new RefineRankingRequest { RefineId = refineId, CharacterId = characterId }) as RefineRankingResponse;
    }

    private RefineHistory Header(string refineId, Rank rank)
    {
        var history = new RefineHistory
        {
            RefineId = refineId,
            RefineName = seasons.Find(refineId, DateTimeOffset.UtcNow)?.Name ?? "",
            HalfSectionNumber = RefineStarter.HalfSectionNumber,
            RefineGradeType = rank.RefineGradeType,
            GradeNumber = rank.GradeNumber,
            RefineScore = rank.RefineScore,
            ClearedTime = rank.Profile?.LastLoginTime ?? 0,
            ProducerLevel = rank.Profile?.Level ?? 0,
            IdolCardId = rank.IdolCardId,
            IdolCardSkinId = rank.IdolCardSkinId,
            LevelLimitRank = IdolCardLevelLimitRank._1,
        };
        if (master.Find<Master.IdolCard>(rank.IdolCardId) is { } idol)
        {
            history.ProduceCards.Add(new ProduceCard { Id = idol.ProduceCardId });
        }
        return history;
    }

    private static int EstimateRank(long score, long lastScore, int shown, int limit)
    {
        var ratio = Math.Clamp(Math.Log(1 + score) / Math.Log(2 + Math.Max(1, lastScore)), 0, 1);
        return Math.Clamp(limit - (int)(ratio * (limit - shown)), shown + 1, limit);
    }

    private static bool IsBetter(int gradeNumber, long score, int otherGradeNumber, long otherScore)
    {
        return gradeNumber < otherGradeNumber || gradeNumber == otherGradeNumber && score > otherScore;
    }

    private static GameErrorException Missing(RefineHistoryRequest request)
    {
        return new GameErrorException(ErrorCode.RefineHistoryNotFound, $"no refine history of {request.CharacterId} in {request.RefineId}");
    }
}
