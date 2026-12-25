using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class ProduceLives
{
    public sealed record Live(string MusicId, ProduceLiveType Type, bool Common);

    public static bool CanChangeMusic(Master.ProduceGroup group, UserProduceGroupCharacter row)
    {
        return group.Type == ProduceType.NextIdolAudition && group.IsForceLiveCommon && row.EndingLiveType != ProduceLiveType.Unknown && row.EndingLiveType <= group.DisableForceLiveCommonEndingLiveType;
    }

    public static Master.ProduceCharacterUnitOverrideLiveCostume? UnitCostume(UserTransaction tx, MasterStore master, string characterId, string produceGroupId)
    {
        var unit = master.All<Master.ProduceCharacterUnit>().FirstOrDefault(u => u.TargetCharacterId == characterId && u.ProduceGroupId == produceGroupId);
        return unit is null
            ? null
            : master.All<Master.ProduceCharacterUnitOverrideLiveCostume>().FirstOrDefault(c => c.ProduceCharacterUnitId == unit.Id && c.TargetCharacterId == characterId && Conditions.Met(tx, master, c.ConditionSetId));
    }

    public static void Prepare(UserTransaction tx, MasterStore master, UserProduceProgress progress)
    {
        var group = master.Get<Master.ProduceGroup>(progress.ProduceGroupId);
        var row = tx.Find<UserProduceGroupCharacter>(progress.CharacterId, group.Id);
        progress.DisableForceLiveCommon = row is not null && CanChangeMusic(group, row) && (row.DisableForceLiveCommon || tx.Single<UserPreference>().ProduceDisableForceLiveCommon);
        progress.HasForceLiveCommonIdolCard = CommonCard(master, progress) is { } card && tx.Find<UserIdolCard>(card) is not null;
        progress.EnableProduceCharacterUnitOverrideLiveCostume = row is { EnableProduceCharacterUnitOverrideLiveCostume: true } && UnitCostume(tx, master, progress.CharacterId, group.Id) is not null;
    }

    public static Live? Played(MasterStore master, UserProduceProgress progress)
    {
        var group = master.Get<Master.ProduceGroup>(progress.ProduceGroupId);
        var type = progress.LiveType == ProduceLiveType.E && !group.IsForceLiveCommon ? ProduceLiveType.D : progress.LiveType;
        if (type is ProduceLiveType.Unknown or ProduceLiveType.E)
        {
            return null;
        }
        var music = master.Find<Master.IdolCardSkin>(progress.IdolCardSkinId)?.MusicId ?? "";
        if ((!group.IsForceLiveCommon || progress.DisableForceLiveCommon) && master.All<Master.ProduceLive>().Any(l => l.MusicId == music && l.Type == type))
        {
            return new Live(music, type, false);
        }
        var common = master.All<Master.ProduceGroupLiveCommon>()
            .Where(l => l.ProduceGroupId == group.Id && l.CharacterId == progress.CharacterId && (!l.NeedForceLiveCommonIdolCard || progress.HasForceLiveCommonIdolCard) && l.Type >= type)
            .MinBy(l => l.Type);
        return common is null ? null : new Live(common.MusicId, common.Type, true);
    }

    public static (string CostumeId, string HeadId) Costume(UserTransaction tx, MasterStore master, UserProduceProgress progress, Live? live)
    {
        if (progress.EnableProduceCharacterUnitOverrideLiveCostume && UnitCostume(tx, master, progress.CharacterId, progress.ProduceGroupId) is { } unit)
        {
            return (unit.OverrideCostumeId, unit.OverrideCostumeHeadId);
        }
        if (progress.IsChangeCostumeLive && tx.Find<UserCharacterCostume>(progress.CharacterId, CostumeSetType.ProduceLive) is { CostumeId.Length: > 0 } custom)
        {
            return (custom.CostumeId, custom.CostumeHeadId);
        }
        var skinId = progress.IdolCardSkinId;
        if (live is { Common: true } && !progress.DisableForceLiveCommon && progress.HasForceLiveCommonIdolCard && CommonCard(master, progress) is { } card)
        {
            skinId = master.Get<Master.IdolCard>(card).OriginalIdolCardSkinId;
        }
        var skin = master.Find<Master.IdolCardSkin>(skinId);
        var character = master.Find<Master.Character>(progress.CharacterId);
        return (Or(skin?.CostumeId, character?.LiveCostumeId), Or(skin?.CostumeHeadId, character?.LiveCostumeHeadId));

        static string Or(string? id, string? fallback) => string.IsNullOrEmpty(id) ? fallback ?? "" : id;
    }

    private static string? CommonCard(MasterStore master, UserProduceProgress progress)
    {
        var card = master.All<Master.ProduceCharacter>().FirstOrDefault(c => c.ProduceId == progress.ProduceId && c.CharacterId == progress.CharacterId)?.ForceLiveCommonIdolCardId;
        return string.IsNullOrEmpty(card) ? null : card;
    }
}
