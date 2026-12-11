using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Cards;

public sealed class Collection(MasterStore master)
{
    public bool OwnsIdolCard(UserTransaction tx, string idolCardId) => tx.Find<UserIdolCard>(idolCardId) is not null;

    public void GrantIdolCard(UserTransaction tx, string idolCardId, string idolCardSkinId)
    {
        var definition = master.Get<Master.IdolCard>(idolCardId);
        if (tx.Find<UserIdolCard>(idolCardId) is null)
        {
            tx.Put(new UserIdolCard { IdolCardId = idolCardId, IdolCardSkinId = idolCardSkinId, CreatedTime = tx.Now.ToUnixTimeMilliseconds() });
        }
        GrantSkin(tx, idolCardSkinId);
        GrantCostume(tx, definition.AnotherCostumeId, definition.AnotherCostumeHeadId);
    }

    public Common.RewardResult GrantSupportCard(UserTransaction tx, string supportCardId)
    {
        _ = master.Get<Master.SupportCard>(supportCardId);
        var card = tx.Find<UserSupportCard>(supportCardId);
        if (card is null)
        {
            tx.Put(new UserSupportCard { SupportCardId = supportCardId, Level = 1, CreatedTime = tx.Now.ToUnixTimeMilliseconds() });
            return new Common.RewardResult { ResourceType = ResourceType.SupportCard, ResourceId = supportCardId, Quantity = 1, AfterQuantity = 1, IsNew = true };
        }
        var before = 1L + card.StockQuantity;
        card.StockQuantity++;
        tx.Put(card);
        return new Common.RewardResult { ResourceType = ResourceType.SupportCard, ResourceId = supportCardId, Quantity = 1, BeforeQuantity = before, AfterQuantity = before + 1 };
    }

    public void OwnEverything(UserTransaction tx)
    {
        var now = tx.Now.ToUnixTimeMilliseconds();
        GrantOwnedSkinMusic(tx);
        var potentials = master.All<Master.IdolCardPotential>().GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.Max(p => p.Rank));
        var skins = master.All<Master.IdolCardSkin>().Where(s => s.ViewStartTime <= now).ToLookup(s => s.IdolCardId);
        foreach (var definition in master.All<Master.IdolCard>().Where(c => c.ViewStartTime <= now))
        {
            var card = tx.Find<UserIdolCard>(definition.Id);
            if (card is null)
            {
                GrantIdolCard(tx, definition.Id, definition.OriginalIdolCardSkinId);
                card = tx.Find<UserIdolCard>(definition.Id)!;
            }
            var potential = potentials.GetValueOrDefault(definition.IdolCardPotentialId);
            if (card.LevelLimitRank < definition.MaxIdolCardLevelLimitRank || card.PotentialRank < potential)
            {
                card.LevelLimitRank = definition.MaxIdolCardLevelLimitRank > card.LevelLimitRank ? definition.MaxIdolCardLevelLimitRank : card.LevelLimitRank;
                card.PotentialRank = potential > card.PotentialRank ? potential : card.PotentialRank;
                tx.Put(card);
            }
            foreach (var skin in skins[definition.Id])
            {
                GrantSkin(tx, skin.Id);
            }
        }
        var limits = master.All<Master.SupportCardLevelLimit>().GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.MaxBy(l => l.Rank)!);
        foreach (var definition in master.All<Master.SupportCard>().Where(c => c.ViewStartTime <= now))
        {
            if (!limits.TryGetValue(definition.SupportCardLevelLimitId, out var top))
            {
                continue;
            }
            var card = tx.Find<UserSupportCard>(definition.Id) ?? new UserSupportCard { SupportCardId = definition.Id, Level = 1, CreatedTime = now };
            if (card.LevelLimitRank < top.Rank || card.Level < top.LevelLimit || tx.Find<UserSupportCard>(definition.Id) is null)
            {
                card.LevelLimitRank = top.Rank;
                card.Level = Math.Max(card.Level, top.LevelLimit);
                tx.Put(card);
            }
        }
    }

    private void GrantSkin(UserTransaction tx, string idolCardSkinId)
    {
        if (tx.Find<UserIdolCardSkin>(idolCardSkinId) is not null)
        {
            return;
        }
        tx.Put(new UserIdolCardSkin { IdolCardSkinId = idolCardSkinId });
        if (master.Find<Master.IdolCardSkin>(idolCardSkinId) is { } skin)
        {
            GrantCostume(tx, skin.CostumeId, skin.CostumeHeadId);
            GrantMusic(tx, skin.MusicId);
        }
    }

    public void GrantOwnedSkinMusic(UserTransaction tx)
    {
        var owned = tx.All<UserMusic>().Select(m => m.MusicId).ToHashSet(StringComparer.Ordinal);
        foreach (var skin in tx.All<UserIdolCardSkin>())
        {
            if (master.Find<Master.IdolCardSkin>(skin.IdolCardSkinId)?.MusicId is { Length: > 0 } musicId && !owned.Contains(musicId))
            {
                GrantMusic(tx, musicId);
                owned.Add(musicId);
            }
        }
    }

    public void GrantMusic(UserTransaction tx, string musicId)
    {
        if (musicId.Length == 0 || master.Find<Master.Music>(musicId) is null)
        {
            return;
        }
        if (tx.Find<UserMusic>(musicId) is null)
        {
            tx.Put(new UserMusic { MusicId = musicId });
        }
        foreach (var instrumental in master.All<Master.Music>().Where(m => m.UnlockMusicIds.Contains(musicId)))
        {
            if (tx.Find<UserMusic>(instrumental.Id) is null)
            {
                tx.Put(new UserMusic { MusicId = instrumental.Id });
            }
        }
    }

    public static void GrantCostume(UserTransaction tx, string costumeId, string costumeHeadId)
    {
        if (costumeId.Length > 0 && tx.Find<UserCostume>(costumeId) is null)
        {
            tx.Put(new UserCostume { CostumeId = costumeId });
        }
        if (costumeHeadId.Length > 0 && tx.Find<UserCostumeHead>(costumeHeadId) is null)
        {
            tx.Put(new UserCostumeHead { CostumeHeadId = costumeHeadId });
        }
    }
}
