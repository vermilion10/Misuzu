using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Cards;

public static class CardSkins
{
    public static void Change(UserTransaction tx, MasterStore master, ProduceChangeProduceCardSkinRequest request)
    {
        if (!master.All<Master.ProduceCard>().Any(c => c.Id == request.ProduceCardId))
        {
            throw GameErrorException.NotFound($"card {request.ProduceCardId}");
        }
        if (request.CharacterId.Length > 0 && master.Find<Master.Character>(request.CharacterId) is null)
        {
            throw GameErrorException.NotFound($"character {request.CharacterId}");
        }
        if (!request.ShouldRemove && request.ProduceCardSkinId.Length > 0)
        {
            var skin = master.Find<Master.ProduceCardSkin>(request.ProduceCardSkinId) ?? throw GameErrorException.NotFound($"card skin {request.ProduceCardSkinId}");
            if (skin.ProduceCardId != request.ProduceCardId || tx.Find<UserProduceCardSkin>(skin.Id) is null)
            {
                throw GameErrorException.Invalid($"card {request.ProduceCardId} cannot use skin {skin.Id}");
            }
        }
        var row = tx.Find<UserProduceCardSkinPreference>(request.ProduceCardId) ?? new UserProduceCardSkinPreference { ProduceCardId = request.ProduceCardId };
        if (request.CharacterId.Length == 0)
        {
            row.ProduceCardSkinId = request.ShouldRemove ? "" : request.ProduceCardSkinId;
        }
        else
        {
            if (row.CharacterProduceCardSkins.FirstOrDefault(c => c.CharacterId == request.CharacterId) is { } current)
            {
                row.CharacterProduceCardSkins.Remove(current);
            }
            if (!request.ShouldRemove)
            {
                row.CharacterProduceCardSkins.Add(new UserProduceCardSkinPreference.Types.CharacterProduceCardSkin { CharacterId = request.CharacterId, ProduceCardSkinId = request.ProduceCardSkinId });
            }
        }
        if (row.ProduceCardSkinId.Length == 0 && row.CharacterProduceCardSkins.Count == 0)
        {
            tx.Delete(row);
        }
        else
        {
            tx.Put(row);
        }
    }

    public static IEnumerable<(string CardId, string SkinId)> For(UserTransaction tx, string characterId)
    {
        return tx.All<UserProduceCardSkinPreference>()
            .Select(p => (p.ProduceCardId, p.CharacterProduceCardSkins.FirstOrDefault(c => c.CharacterId == characterId)?.ProduceCardSkinId ?? p.ProduceCardSkinId))
            .Where(p => p.Item2.Length > 0);
    }
}
