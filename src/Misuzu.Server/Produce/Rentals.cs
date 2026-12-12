using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Cards;
using Misuzu.Server.Handlers;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class Rentals
{
    public const string PublicUserId = "MISUZURT";
    private const string RecordedSupportCards = "/client.api.Produce/ListRentalSupportCard";

    private static readonly ConcurrentDictionary<string, Common.Memory?> Memories = new(StringComparer.Ordinal);

    public static ProduceListRentalSupportCardResponse SupportCards(MasterStore master, ReplayStore replay)
    {
        var response = new ProduceListRentalSupportCardResponse();
        foreach (var (card, level, rank) in TopSupportCards(master))
        {
            response.SupportCards.Add(new ProduceListRentalSupportCardResponse.Types.RentalSupportCard
            {
                Profile = Profile(),
                SupportCardId = card.Id,
                Level = level,
                LevelLimitRank = rank,
                Following = true,
                FollowedBy = true,
            });
        }
        if (replay.Find(RecordedSupportCards) is ProduceListRentalSupportCardResponse recorded)
        {
            response.NpcSupportCards.AddRange(recorded.NpcSupportCards);
        }
        return response;
    }

    public static ProduceListRentalMemoryResponse MemoryList(UserTransaction tx, MasterStore master)
    {
        var response = new ProduceListRentalMemoryResponse();
        var photos = tx.All<UserMemory>().Where(m => m.ImagePath.Length > 0)
            .GroupBy(m => m.IdolCardId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.MaxBy(m => m.Power)!.ImagePath, StringComparer.Ordinal);
        foreach (var memory in AllMemories(tx, master))
        {
            var shown = memory.Clone();
            shown.ImagePath = photos.GetValueOrDefault(memory.IdolCardId, "");
            response.Memories.Add(new ProduceListRentalMemoryResponse.Types.RentalMemory
            {
                Profile = Profile(),
                UserMemoryId = memory.UserMemoryId,
                Following = true,
                FollowedBy = true,
                Money = 0,
                Memory = shown,
            });
        }
        return response;
    }

    public static (int Level, SupportCardLevelLimitRank Rank)? SupportCard(MasterStore master, ReplayStore replay, string supportCardId, string publicUserId)
    {
        if (publicUserId == PublicUserId)
        {
            return TopSupportCards(master).Where(c => c.Card.Id == supportCardId).Select(c => ((int, SupportCardLevelLimitRank)?)(c.Level, c.Rank)).FirstOrDefault();
        }
        var npc = (replay.Find(RecordedSupportCards) as ProduceListRentalSupportCardResponse)?.NpcSupportCards
            .FirstOrDefault(c => c.SupportCardId == supportCardId && c.Profile?.PublicUserId == publicUserId);
        return npc is null ? null : (npc.Level, npc.LevelLimitRank);
    }

    public static Common.Memory? Memory(UserTransaction tx, MasterStore master, string userMemoryId)
    {
        return AllMemories(tx, master).FirstOrDefault(m => m.UserMemoryId == userMemoryId)?.Clone();
    }

    private static IEnumerable<(Master.SupportCard Card, int Level, SupportCardLevelLimitRank Rank)> TopSupportCards(MasterStore master)
    {
        var limits = master.All<Master.SupportCardLevelLimit>().GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.MaxBy(l => l.Rank)!);
        return master.All<Master.SupportCard>()
            .Where(c => limits.ContainsKey(c.SupportCardLevelLimitId))
            .OrderByDescending(c => c.Rarity)
            .ThenBy(c => c.Id, StringComparer.Ordinal)
            .Select(c => (c, limits[c.SupportCardLevelLimitId].LevelLimit, limits[c.SupportCardLevelLimitId].Rank));
    }

    private static IEnumerable<Common.Memory> AllMemories(UserTransaction tx, MasterStore master)
    {
        var owned = tx.All<UserIdolCard>().Select(c => c.IdolCardId).ToHashSet(StringComparer.Ordinal);
        return master.All<Master.IdolCard>()
            .Where(c => c.Rarity == IdolCardRarity.Ssr && owned.Contains(c.Id))
            .OrderBy(c => c.Id, StringComparer.Ordinal)
            .Select(c => Memories.GetOrAdd(c.Id, id => Make(tx, master, id)))
            .OfType<Common.Memory>();
    }

    private static Common.Memory? Make(UserTransaction tx, MasterStore master, string idolCardId)
    {
        var maker = new MemoryMaker(master, new Random(Seed(idolCardId)));
        var top = maker.Grades(MemoryMaker.Mode.FirstStar).MaxBy(g => g.Threshold)!.Grade;
        try
        {
            var result = maker.Random(tx, idolCardId, MemoryMaker.Mode.FirstStar, top);
            var memory = MessageCopy.ByName(result.Memory, new Common.Memory());
            memory.UserMemoryId = Id(idolCardId);
            memory.ImagePath = "";
            return memory;
        }
        catch (GameErrorException)
        {
            return null;
        }
    }

    private static Common.SimpleProfile Profile() => new() { PublicUserId = PublicUserId, Name = "Misuzu", Level = 99, Comment = "よろしくお願いします！" };

    private static int Seed(string text) => BitConverter.ToInt32(MD5.HashData(Encoding.UTF8.GetBytes(text)), 0);

    private static string Id(string idolCardId) => new Guid(MD5.HashData(Encoding.UTF8.GetBytes("rental:" + idolCardId))).ToString();
}
