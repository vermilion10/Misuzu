using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.State;

namespace Misuzu.Server.Handlers;

public static class AccountHandlers
{
    public static void Register(GrpcDispatcher dispatcher)
    {
        dispatcher.Map<Empty>("/client.api.User/Get", (_, tx) =>
        {
            var data = tx.Snapshot();
            foreach (var count in data.UserCountList.Where(c => c.DailyCount > 0 && Counters.Day(c.UpdatedTime) != Counters.Day(tx.Now)))
            {
                count.DailyCount = 0;
            }
            return new UserGetResponse { UserData = data };
        });

        dispatcher.Map<ProfileUpdateNameRequest>("/client.api.Profile/UpdateName", (request, tx) =>
            UpdateProfile(tx, profile => profile.Name = request.Name));

        dispatcher.Map<ProfileUpdateCommentRequest>("/client.api.Profile/UpdateComment", (request, tx) =>
            UpdateProfile(tx, profile => profile.Comment = request.Comment));

        dispatcher.Map<ProfileUpdateBirthdayRequest>("/client.api.Profile/UpdateBirthday", (request, tx) =>
        {
            if (request.Month is < 1 or > 12 || request.Day is < 1 or > 31)
            {
                throw GameErrorException.Invalid($"birthday {request.Month}/{request.Day}");
            }
            return UpdateProfile(tx, profile =>
            {
                profile.BornMonth = request.Month;
                profile.BornDay = request.Day;
                profile.LastBirthdayUpdatedTime = tx.Now.ToUnixTimeMilliseconds();
            });
        });

        dispatcher.Map<ProfileUpdateSupportCardRequest>("/client.api.Profile/UpdateSupportCard", (request, tx) =>
        {
            _ = tx.Find<UserSupportCard>(request.SupportCardId) ?? throw GameErrorException.NotFound($"support card {request.SupportCardId}");
            return UpdateProfile(tx, profile => profile.SupportCardId = request.SupportCardId);
        });

        dispatcher.Map<ProfileUpdateMemoryRequest>("/client.api.Profile/UpdateMemory", (request, tx) =>
        {
            _ = RequireMemory(tx, request.UserMemoryId);
            return UpdateProfile(tx, profile => profile.UserMemoryId = request.UserMemoryId);
        });

        dispatcher.Map<ProfileUpdateBadgeRequest>("/client.api.Profile/UpdateBadge", (request, tx) =>
        {
            if (request.BadgeId.Length > 0)
            {
                _ = tx.Find<UserBadge>(request.BadgeId) ?? throw GameErrorException.NotFound($"badge {request.BadgeId}");
            }
            return UpdateProfile(tx, profile => profile.BadgeId = request.BadgeId);
        });

        dispatcher.Map<HomeSetCharactersRequest>("/client.api.Home/SetCharacters", (request, tx) =>
        {
            foreach (var character in request.Characters)
            {
                tx.Put(new UserHomeCharacter
                {
                    HomeType = character.HomeType,
                    CharacterId = character.CharacterId,
                    IsRandom = character.IsRandom,
                });
            }
            return null;
        });

        dispatcher.Map<CostumeSetRequest>("/client.api.Costume/Set", (request, tx) =>
        {
            var costume = tx.Find<UserCharacterCostume>(request.CharacterId, request.SetType)
                ?? new UserCharacterCostume { CharacterId = request.CharacterId, SetType = request.SetType };
            costume.CostumeId = request.CostumeId;
            costume.CostumeHeadId = request.CostumeHeadId;
            costume.UseDefaultCostumeHead = false;
            tx.Put(costume);
            return null;
        });

        dispatcher.Map<MemoryUpdateProtectionRequest>("/client.api.Memory/UpdateProtection", (request, tx) =>
        {
            var memory = RequireMemory(tx, request.UserMemoryId);
            memory.IsProtected = request.IsProtected;
            tx.Put(memory);
            return null;
        });

        dispatcher.Map<MemoryUpdateTagSettingRequest>("/client.api.Memory/UpdateTagSetting", (request, tx) =>
        {
            var memory = RequireMemory(tx, request.UserMemoryId);
            memory.MemoryTagId = request.MemoryTagId;
            tx.Put(memory);
            return null;
        });

        dispatcher.Map<MemoryUpdateResearchFavoriteRequest>("/client.api.Memory/UpdateResearchFavorite", (request, tx) =>
        {
            var memory = RequireMemory(tx, request.UserMemoryId);
            memory.IsResearchFavorite = request.IsResearchFavorite;
            tx.Put(memory);
            return null;
        });

        dispatcher.Map<MemoryReshootingRequest>("/client.api.Memory/Reshooting", (request, tx) =>
        {
            var memory = RequireMemory(tx, request.UserMemoryId);
            if (memory.IsProtected)
            {
                throw GameErrorException.Invalid($"memory {memory.UserMemoryId} is protected");
            }
            memory.ReshootingCount++;
            memory.ImagePath = PhotoStorage.MemoryPath(tx.Single<User>().PublicUserId, $"{memory.UserMemoryId}_{memory.ReshootingCount}");
            memory.AssetId = "";
            tx.Put(memory);
            return null;
        });

        dispatcher.Map<MemoryInheritRequest>("/client.api.Memory/Inherit", (request, tx) =>
        {
            if (tx.Single<UserMemoryInherit>().UserMemoryId.Length > 0)
            {
                throw GameErrorException.Invalid("a memory inherit is already pending");
            }
            if (request.BaseUserMemoryId == request.MaterialUserMemoryId)
            {
                throw GameErrorException.Invalid("base and material are the same memory");
            }
            var target = RequireMemory(tx, request.BaseUserMemoryId);
            var material = RequireMemory(tx, request.MaterialUserMemoryId);
            if (material.IsProtected)
            {
                throw GameErrorException.Invalid($"memory {material.UserMemoryId} is protected");
            }
            var slot = material.ExamBattleProduceCards.ToList().FindIndex(card => card.Id == request.ChangeProduceCardId);
            if (slot < 0 || slot >= target.ExamBattleProduceCards.Count)
            {
                throw GameErrorException.Invalid($"card {request.ChangeProduceCardId} cannot be inherited");
            }
            Inventory.Consume(tx, MemoryInheritItemId, 1);

            var inherited = material.ExamBattleProduceCards[slot].Clone();
            if (request.AfterProduceCardId.Length > 0)
            {
                inherited.Id = request.AfterProduceCardId;
            }
            var pending = new UserMemoryInherit { UserMemoryId = target.UserMemoryId };
            pending.ExamBattleProduceCards.AddRange(target.ExamBattleProduceCards.Select(card => card.Clone()));
            pending.ExamBattleProduceCards[slot] = inherited;
            tx.Put(pending);
            tx.Delete(material);

            var before = MessageCopy.ByName(target, new Campus.Common.Proto.Client.Common.Memory());
            var after = before.Clone();
            after.ExamBattleProduceCards.Clear();
            after.ExamBattleProduceCards.AddRange(pending.ExamBattleProduceCards.Select(card => card.Clone()));
            return new MemoryInheritResponse { BeforeMemory = before, AfterMemory = after };
        });

        dispatcher.Map<MemoryFixInheritRequest>("/client.api.Memory/FixInherit", (request, tx) =>
        {
            var pending = tx.Single<UserMemoryInherit>();
            if (pending.UserMemoryId.Length == 0)
            {
                throw GameErrorException.Invalid("no memory inherit is pending");
            }
            if (request.SelectAfter && tx.Find<UserMemory>(pending.UserMemoryId) is { } memory)
            {
                memory.ExamBattleProduceCards.Clear();
                memory.ExamBattleProduceCards.AddRange(pending.ExamBattleProduceCards);
                tx.Put(memory);
            }
            tx.Delete(pending);
            return null;
        });

        dispatcher.Map<TutorialUnlockFeatureRequest>("/client.api.Tutorial/UnlockFeature", (request, tx) =>
        {
            if (tx.All<UserTutorial>().All(t => t.Type != request.Type))
            {
                tx.Put(new UserTutorial { Type = request.Type });
            }
            return null;
        });

        dispatcher.Map<TutorialProgressRequest>("/client.api.Tutorial/Progress", (request, tx) =>
        {
            tx.Put(new UserTutorial { Type = request.Type, Step = request.Step });
            return null;
        });

        dispatcher.Map<StoryReadRequest>("/client.api.Story/Read", (request, tx) =>
        {
            var story = tx.Find<UserStory>(request.StoryId) ?? new UserStory { StoryId = request.StoryId };
            if (!story.Read)
            {
                story.Read = true;
                tx.Put(story);
            }
            return null;
        });

        dispatcher.Map<StoryReadProduceStoryRequest>("/client.api.Story/ReadProduceStory", (request, tx) =>
        {
            if (tx.Find<UserProduceStory>(request.ProduceStoryId) is { Read: false } story)
            {
                story.Read = true;
                tx.Put(story);
            }
            return null;
        });

        dispatcher.Map<ProduceUpdateMemoryDeckRequest>("/client.api.Produce/UpdateMemoryDeck", (request, tx) =>
        {
            foreach (var deck in request.Decks)
            {
                foreach (var id in deck.UserMemoryIds.Where(id => id.Length > 0))
                {
                    _ = RequireMemory(tx, id);
                }
                var row = new UserProduceMemoryDeck { ProduceType = deck.ProduceType, Number = deck.Number, Name = deck.Name };
                row.UserMemoryIds.AddRange(deck.UserMemoryIds);
                tx.Put(row);
            }
            return null;
        });

        dispatcher.Map<ProduceUpdateSupportCardDeckRequest>("/client.api.Produce/UpdateSupportCardDeck", (request, tx) =>
        {
            foreach (var deck in request.Decks)
            {
                foreach (var id in deck.SupportCardIds.Where(id => id.Length > 0))
                {
                    _ = tx.Find<UserSupportCard>(id) ?? throw GameErrorException.NotFound($"support card {id}");
                }
                var row = new UserProduceSupportCardDeck { ProduceType = deck.ProduceType, Number = deck.Number, Name = deck.Name };
                row.SupportCardIds.AddRange(deck.SupportCardIds);
                tx.Put(row);
            }
            return null;
        });
    }

    private const string MemoryInheritItemId = "item-memory-inherit";

    private static UserMemory RequireMemory(UserTransaction tx, string userMemoryId)
    {
        return tx.Find<UserMemory>(userMemoryId) ?? throw GameErrorException.NotFound($"memory {userMemoryId}");
    }

    private static Google.Protobuf.IMessage? UpdateProfile(UserTransaction tx, Action<UserProfile> change)
    {
        var profile = tx.Single<UserProfile>();
        change(profile);
        tx.Put(profile);
        return null;
    }
}
