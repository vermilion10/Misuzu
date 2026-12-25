using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Cards;
using Misuzu.Server.Produce;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Handlers;

public static class PreferenceHandlers
{
    public static void Register(GrpcDispatcher dispatcher, MasterStore master)
    {
        dispatcher.Map<PreferenceUpdateRequest>("/client.api.Preference/Update", (request, tx) =>
        {
            var row = tx.Single<UserPreference>();
            foreach (var type in request.PreferenceTypes)
            {
                switch (type)
                {
                    case PreferenceType.PhotoButtonExecuteType when request.PhotoButtonExecuteType != PhotoButtonExecuteType.Unknown:
                        row.PhotoButtonExecuteType = request.PhotoButtonExecuteType;
                        break;
                    case PreferenceType.ProduceDisableForceLiveCommon:
                        row.ProduceDisableForceLiveCommon = request.ProduceDisableForceLiveCommon;
                        break;
                    case PreferenceType.ProduceNextIdolAuditionProEasyMode:
                        row.ProduceNextIdolAuditionProEasyMode = request.ProduceNextIdolAuditionProEasyMode;
                        break;
                    case PreferenceType.ProduceDisableSupportCardEventProduceCardUpgrade:
                        row.ProduceDisableSupportCardEventProduceCardUpgrade = request.ProduceDisableSupportCardEventProduceCardUpgrade;
                        break;
                    case PreferenceType.ProduceHatsuboshiIdolFestivalEasyMode:
                        row.ProduceHatsuboshiIdolFestivalEasyMode = request.ProduceHatsuboshiIdolFestivalEasyMode;
                        break;
                    case PreferenceType.ProducerRankingEndTimeDisplayDisable:
                        row.ProducerRankingEndTimeDisplayDisable = request.ProducerRankingEndTimeDisplayDisable;
                        break;
                    default:
                        throw GameErrorException.Invalid($"preference {type}");
                }
            }
            tx.Put(row);
            return null;
        });

        dispatcher.Map<ProduceChangeCostumeRequest>("/client.api.Produce/ChangeCostume", (request, tx) =>
        {
            var run = new ProduceRun(tx, master, Random.Shared);
            if (!run.IsActive)
            {
                throw GameErrorException.Invalid("no produce is in progress");
            }
            run.Progress.IsChangeCostumeProduce = request.Produce;
            run.Progress.IsChangeCostumeLive = request.Live;
            run.Progress.IsChangeCostumeTraining = request.Training;
            run.Progress.ChangeCostumeLiveUnitCharacterIds.Clear();
            run.Progress.ChangeCostumeLiveUnitCharacterIds.AddRange(request.ChangeCostumeLiveUnitCharacterIds);
            run.Progress.ChangeCostumeTrainingUnitCharacterIds.Clear();
            run.Progress.ChangeCostumeTrainingUnitCharacterIds.AddRange(request.ChangeCostumeTrainingUnitCharacterIds);
            run.SaveProgress();
            return null;
        });

        dispatcher.Map<ProduceChangeProduceCardConversionsRequest>("/client.api.Produce/ChangeProduceCardConversions", (request, tx) =>
        {
            foreach (var change in request.ProduceCardConversions)
            {
                var conversion = master.All<Master.ProduceCardConversion>().FirstOrDefault(c => c.BeforeProduceCardId == change.BeforeProduceCardId && c.AfterProduceCardId == change.AfterProduceCardId)
                    ?? throw GameErrorException.NotFound($"card conversion {change.BeforeProduceCardId} -> {change.AfterProduceCardId}");
                if (change.Enable && !Conditions.Met(tx, master, conversion.ConditionSetId))
                {
                    throw GameErrorException.Invalid($"card conversion {change.BeforeProduceCardId} is locked");
                }
                var row = tx.Find<UserProduceCardConversion>(change.BeforeProduceCardId, change.AfterProduceCardId)
                    ?? new UserProduceCardConversion { BeforeProduceCardId = change.BeforeProduceCardId, AfterProduceCardId = change.AfterProduceCardId };
                row.Enable = change.Enable;
                tx.Put(row);
            }
            return null;
        });

        dispatcher.Map<ProduceChangeForceLiveCommonRequest>("/client.api.Produce/ChangeForceLiveCommon", (request, tx) =>
        {
            var group = master.Find<Master.ProduceGroup>(request.ProduceGroupId) ?? throw GameErrorException.NotFound($"produce group {request.ProduceGroupId}");
            var row = tx.Find<UserProduceGroupCharacter>(request.CharacterId, group.Id);
            if (row is null || !ProduceLives.CanChangeMusic(group, row))
            {
                throw GameErrorException.Invalid($"the live of {request.CharacterId} in {group.Id} cannot be changed");
            }
            row.DisableForceLiveCommon = request.DisableForceLiveCommon;
            tx.Put(row);
            return null;
        });

        dispatcher.Map<ProduceChangeProduceCharacterUnitOverrideLiveCostumeRequest>("/client.api.Produce/ChangeProduceCharacterUnitOverrideLiveCostume", (request, tx) =>
        {
            if (ProduceLives.UnitCostume(tx, master, request.CharacterId, request.ProduceGroupId) is null)
            {
                throw GameErrorException.Invalid($"{request.CharacterId} has no unit costume in {request.ProduceGroupId}");
            }
            var row = tx.Find<UserProduceGroupCharacter>(request.CharacterId, request.ProduceGroupId)
                ?? new UserProduceGroupCharacter { CharacterId = request.CharacterId, ProduceGroupId = request.ProduceGroupId };
            row.EnableProduceCharacterUnitOverrideLiveCostume = request.EnableProduceCharacterUnitOverrideLiveCostume;
            tx.Put(row);
            return null;
        });

        dispatcher.Map<ProduceChangeProduceCardSkinRequest>("/client.api.Produce/ChangeProduceCardSkin", (request, tx) =>
        {
            CardSkins.Change(tx, master, request);
            return null;
        });
    }
}
