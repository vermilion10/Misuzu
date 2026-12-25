using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Handlers;
using Misuzu.Server.Produce;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Social;

public sealed class ProducerRankings(MasterStore master, ReplayStore replay, PlayerDirectory players)
{
    private const string ProduceTable = "ProducerRankingProduce";
    private const string TowerTable = "ProducerRankingTower";
    private const string SeedTable = "ProducerRankingSeed";

    private static readonly (long Score, long Point)[] ProducePoints = [(0, 0), (1000, 3000), (16000, 5000), (26000, 7000)];
    private static readonly (long Score, long Point)[] TowerPoints = [(0, 100), (80_000, 3000), (1_800_000, 5000), (30_000_000, 7000), (80_000_000, 8000)];

    public ProducerRankingTopResponse Top(UserTransaction tx)
    {
        var season = Current(tx) ?? throw GameErrorException.NotFound("no producer ranking season");
        Seed(tx, season, "");
        var response = new ProducerRankingTopResponse { Name = season.Name, StartTime = season.StartTime, EndTime = season.EndTime, FixRankTime = season.FixRankTime };
        response.Characters.AddRange(season.CharacterIds.Select(c => Character(tx, season, c)));
        return response;
    }

    public ProducerRankingTopHistoryResponse TopHistory(UserTransaction tx, string seasonId)
    {
        var season = Season(tx, seasonId);
        var response = new ProducerRankingTopHistoryResponse { Name = season.Name, StartTime = season.StartTime, EndTime = season.EndTime, FixRankTime = season.FixRankTime };
        response.Characters.AddRange(season.CharacterIds.Select(c => Character(tx, season, c)));
        return response;
    }

    public ProducerRankingCharacterResponse Character(UserTransaction tx, string characterId, string publicUserId)
    {
        var (character, profile) = Detail(tx, Season(tx, ""), characterId, publicUserId);
        return new ProducerRankingCharacterResponse { Character = character, Profile = profile };
    }

    public ProducerRankingCharacterHistoryResponse CharacterHistory(UserTransaction tx, string seasonId, string characterId, string publicUserId)
    {
        var (character, profile) = Detail(tx, Season(tx, seasonId), characterId, publicUserId);
        return new ProducerRankingCharacterHistoryResponse { Character = character, Profile = profile };
    }

    public ProducerRankingRankingResponse Ranking(UserTransaction tx, string characterId)
    {
        return new ProducerRankingRankingResponse { CharacterId = characterId, SelfRank = Self(tx, Season(tx, ""), characterId) };
    }

    public ProducerRankingRankingHistoryResponse RankingHistory(UserTransaction tx, string seasonId, string characterId)
    {
        return new ProducerRankingRankingHistoryResponse { CharacterId = characterId, SelfRank = Self(tx, Season(tx, seasonId), characterId) };
    }

    public ProducerRankingGetTowerLayerResponse TowerLayer(UserTransaction tx, string towerId, int number)
    {
        var season = Season(tx, "");
        return Layer(tx, season, towerId, number) ?? new ProducerRankingGetTowerLayerResponse { ProducerRankingId = season.Id };
    }

    public Common.ProducerRankingResult? FinishProduce(UserTransaction tx, UserProduceProgress progress, string userMemoryId)
    {
        if (Open(tx) is not { } season || progress.ProduceHighScoreId.Length > 0 || !season.CharacterIds.Contains(progress.CharacterId) || !Produces(season).Contains(progress.ProduceId))
        {
            return null;
        }
        Seed(tx, season, progress.ResultMemory?.UserMemoryId ?? "");
        var before = Best(tx, season, progress.CharacterId);
        var row = Row(progress.CharacterId, progress.IdolCardId, progress.IdolCardSkinId, progress.ProduceId, userMemoryId, progress.ProduceScore);
        if (row.Point <= (before?.Point ?? 0))
        {
            return null;
        }
        tx.PutLocal(ProduceTable, row, season.Id, row.CharacterId);
        return Result(tx, season, progress.CharacterId, row.Point - (before?.Point ?? 0), "", 0, 0);
    }

    public Common.ProducerRankingResult? FinishTower(UserTransaction tx, string towerId, string characterId, int number, string idolCardId, long score)
    {
        if (Open(tx) is not { } season || !season.CharacterIds.Contains(characterId) || !Layers(season, towerId).Contains(number))
        {
            return null;
        }
        Seed(tx, season, "");
        var before = Layer(tx, season, towerId, number)?.HighScore ?? 0;
        if (score <= before)
        {
            return null;
        }
        tx.PutLocal(TowerTable, new ProducerRankingGetTowerLayerResponse { ProducerRankingId = season.Id, IdolCardId = idolCardId, HighScore = (int)Math.Min(score, int.MaxValue) }, season.Id, towerId, number);
        return Result(tx, season, characterId, 0, towerId, number, TowerPoint(score) - TowerPoint(before));
    }

    private static long Points((long Score, long Point)[] table, long score)
    {
        if (score <= 0)
        {
            return 0;
        }
        var next = Math.Clamp(Array.FindIndex(table, t => score <= t.Score), 0, table.Length - 1);
        if (score > table[^1].Score)
        {
            next = table.Length - 1;
        }
        var (low, high) = (table[Math.Max(0, next - 1)], table[next]);
        var span = high.Score - low.Score;
        return low.Point + ((score - low.Score) * (high.Point - low.Point) + span - 1) / span;
    }

    public static long ProducePoint(long score) => score <= ProducePoints[^1].Score ? Points(ProducePoints, score) : ProducePoints[^1].Point + ((score - ProducePoints[^1].Score) * 3 + 3) / 4;

    public static long TowerPoint(long score) => Points(TowerPoints, Math.Min(score, TowerPoints[^1].Score));

    private Common.ProducerRankingResult Result(UserTransaction tx, Master.ProducerRanking season, string characterId, long produceDiff, string towerId, int number, long towerDiff)
    {
        var character = Character(tx, season, characterId);
        var result = new Common.ProducerRankingResult { CharacterId = characterId };
        if (character.Produce.Point > 0)
        {
            result.ProduceResults.Add(new Common.ProducerRankingResult.Types.ProduceResult { ProduceGroupId = character.Produce.ProduceGroupId, Point = character.Produce.Point, Diff = produceDiff });
        }
        foreach (var tower in character.Towers)
        {
            result.TowerResults.AddRange(tower.Layers.Select(l => new Common.ProducerRankingResult.Types.TowerResult { TowerId = tower.TowerId, LayerNumber = l.LayerNumber, Point = l.Point, Diff = tower.TowerId == towerId && l.LayerNumber == number ? towerDiff : 0 }));
        }
        return result;
    }

    private Common.SimpleProfile Own(UserTransaction tx) => ProfileHandlers.Simple(tx, replay, master);

    private (ProducerRankingCharacter Character, Common.SimpleProfile Profile) Detail(UserTransaction tx, Master.ProducerRanking season, string characterId, string publicUserId)
    {
        if (publicUserId.Length == 0 || publicUserId == tx.Single<User>().PublicUserId)
        {
            return (Character(tx, season, characterId), Own(tx));
        }
        var profile = players.Find(publicUserId) ?? throw GameErrorException.NotFound($"player {publicUserId}");
        return (Empty(season, characterId), profile);
    }

    private ProducerRankingRank Self(UserTransaction tx, Master.ProducerRanking season, string characterId)
    {
        return new ProducerRankingRank { Point = Character(tx, season, characterId).Point, Profile = Own(tx) };
    }

    private ProducerRankingCharacter Character(UserTransaction tx, Master.ProducerRanking season, string characterId)
    {
        var character = Empty(season, characterId);
        if (Best(tx, season, characterId) is { } best)
        {
            character.Produce = best;
        }
        foreach (var tower in character.Towers)
        {
            foreach (var layer in tower.Layers)
            {
                layer.HighScore = Layer(tx, season, tower.TowerId, layer.LayerNumber)?.HighScore ?? 0;
                layer.Point = TowerPoint(layer.HighScore);
            }
        }
        character.Point = character.Produce.Point + character.Towers.SelectMany(t => t.Layers).Sum(l => l.Point);
        return character;
    }

    private ProducerRankingCharacter Empty(Master.ProducerRanking season, string characterId)
    {
        if (master.Find<Master.Character>(characterId) is null)
        {
            throw GameErrorException.NotFound($"character {characterId}");
        }
        var character = new ProducerRankingCharacter { CharacterId = characterId, Produce = new ProducerRankingCharacterProduce { CharacterId = characterId } };
        foreach (var target in master.All<Master.ProducerRankingTower>().Where(t => t.Id == season.ProducerRankingTowerId && master.Find<Master.Tower>(t.TowerId)?.CharacterId == characterId))
        {
            var tower = new ProducerRankingCharacterTower { CharacterId = characterId, TowerId = target.TowerId };
            tower.Layers.AddRange(target.LayerNumbers.Select(n => new ProducerRankingTowerLayer { LayerNumber = n }));
            character.Towers.Add(tower);
        }
        return character;
    }

    private Master.ProducerRanking? Current(UserTransaction tx)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        return master.All<Master.ProducerRanking>().Where(s => s.StartTime <= now).MaxBy(s => s.StartTime);
    }

    private Master.ProducerRanking? Open(UserTransaction tx) => Current(tx) is { } season && tx.Now.ToUnixTimeMilliseconds() <= season.EndTime ? season : null;

    private Master.ProducerRanking Season(UserTransaction tx, string id)
    {
        var current = Current(tx);
        var season = (id.Length == 0 ? current : master.Find<Master.ProducerRanking>(id)) ?? throw GameErrorException.NotFound($"producer ranking season {id}");
        if (season.Id == current?.Id)
        {
            Seed(tx, season, "");
        }
        return season;
    }

    private HashSet<string> Produces(Master.ProducerRanking season)
    {
        return master.All<Master.ProducerRankingProduce>().Where(p => p.Id == season.ProducerRankingProduceId).Select(p => p.ProduceId).ToHashSet(StringComparer.Ordinal);
    }

    private IEnumerable<int> Layers(Master.ProducerRanking season, string towerId)
    {
        return master.All<Master.ProducerRankingTower>().Where(t => t.Id == season.ProducerRankingTowerId && t.TowerId == towerId).SelectMany(t => t.LayerNumbers);
    }

    private static ProducerRankingCharacterProduce? Best(UserTransaction tx, Master.ProducerRanking season, string characterId) => tx.FindLocal<ProducerRankingCharacterProduce>(ProduceTable, season.Id, characterId);

    private static ProducerRankingGetTowerLayerResponse? Layer(UserTransaction tx, Master.ProducerRanking season, string towerId, int number) => tx.FindLocal<ProducerRankingGetTowerLayerResponse>(TowerTable, season.Id, towerId, number);

    private ProducerRankingCharacterProduce Row(string characterId, string idolCardId, string skinId, string produceId, string userMemoryId, int score)
    {
        return new ProducerRankingCharacterProduce
        {
            CharacterId = characterId,
            IdolCardId = idolCardId,
            IdolCardSkinId = skinId,
            ProduceGroupId = master.All<Master.ProduceGroup>().FirstOrDefault(g => g.ProduceIds.Contains(produceId))?.Id ?? "",
            UserMemoryId = userMemoryId,
            HighScore = score,
            Point = ProducePoint(score),
        };
    }

    private void Seed(UserTransaction tx, Master.ProducerRanking season, string skippedMemoryId)
    {
        if (tx.FindLocal<StringValue>(SeedTable, season.Id) is not null)
        {
            return;
        }
        tx.PutLocal(SeedTable, new StringValue { Value = "done" }, season.Id);
        var rows = new List<ProducerRankingCharacterProduce>();
        var produces = Produces(season);
        var recorded = replay.Every("/client.api.ProducerRanking/Top").OfType<ProducerRankingTopResponse>().Where(t => t.StartTime == season.StartTime).ToList();
        rows.AddRange(recorded.SelectMany(t => t.Characters).Select(c => c.Produce).Where(p => p is { Point: > 0 }).Select(p => p.Clone()));
        rows.AddRange(replay.Every("/client.api.Produce/Result").OfType<ProduceResultResponse>()
            .Where(r => r.ProducerRankingResult is { ProduceResults.Count: > 0 } && r.CommonResponse?.UpdatedData?.UserProduceProgress is not null)
            .Select(r => r.CommonResponse.UpdatedData.UserProduceProgress)
            .Where(p => recorded.Count > 0 && produces.Contains(p.ProduceId))
            .Select(p => Row(p.CharacterId, p.IdolCardId, p.IdolCardSkinId, p.ProduceId, p.ResultMemory?.UserMemoryId ?? "", p.ProduceScore)));
        rows.AddRange(ProduceHistories.All(tx)
            .Where(h => h.Memory is not null && h.Memory.UserMemoryId != skippedMemoryId && !h.IsHighScoreRush && h.ResearchId.Length == 0 && h.ClearedTime >= season.StartTime && h.ClearedTime <= season.EndTime && produces.Contains(h.ProduceId))
            .Select(h => Row(h.Memory.CharacterId, h.IdolCardId, h.IdolCardSkinId, h.ProduceId, h.Memory.UserMemoryId, h.Score)));
        foreach (var best in rows.Where(r => season.CharacterIds.Contains(r.CharacterId)).GroupBy(r => r.CharacterId, StringComparer.Ordinal).Select(g => g.MaxBy(r => r.Point)!))
        {
            tx.PutLocal(ProduceTable, best, season.Id, best.CharacterId);
        }
    }
}
