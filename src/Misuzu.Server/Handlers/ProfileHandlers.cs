using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;

namespace Misuzu.Server.Handlers;

public static class ProfileHandlers
{
    private const string LayoutTable = "MeishiLayout";
    private const string ProfileGet = "/client.api.Profile/Get";
    private const string MeishiList = "/client.api.Meishi/List";

    public static void Register(GrpcDispatcher dispatcher, ReplayStore replay, MasterStore master, Social.Friends friends, Social.Guilds guilds)
    {
        dispatcher.Map<ProfileGetRequest>(ProfileGet, (request, tx) =>
        {
            var context = new CardContext(tx, replay, master);
            var profile = context.IsSelf(request.PublicUserId) ? BuildProfile(context) : friends.Profile(tx, request.PublicUserId);
            profile.JoinedGuildName = guilds.NameFor(tx, profile.PublicUserId, profile.JoinedGuildName);
            return profile;
        });

        dispatcher.Map<MeishiGetRequest>("/client.api.Meishi/Get", (request, tx) =>
        {
            var context = new CardContext(tx, replay, master);
            if (!context.IsSelf(request.PublicUserId))
            {
                return friends.Card(tx, request.PublicUserId);
            }
            return new MeishiGetResponse { Meishi = context.Render(tx.Single<UserProfile>().SelectedMeishiNumber)?.Meishi };
        });

        dispatcher.Map<MeishiGetDetailRequest>("/client.api.Meishi/GetDetail", (request, tx) =>
        {
            var context = new CardContext(tx, replay, master);
            if (!context.IsSelf(request.PublicUserId))
            {
                return replay.FindExact("/client.api.Meishi/GetDetail", request) is MeishiGetDetailResponse recorded
                    ? new MeishiGetDetailResponse { Meishi = recorded.Meishi }
                    : new MeishiGetDetailResponse { Meishi = friends.Card(tx, request.PublicUserId).Meishi };
            }
            var card = context.Render(request.Number) ?? throw GameErrorException.NotFound($"meishi {request.Number}");
            return new MeishiGetDetailResponse { Meishi = card.Meishi };
        });

        dispatcher.Map<Empty>(MeishiList, (_, tx) =>
        {
            var context = new CardContext(tx, replay, master);
            var response = new MeishiListResponse();
            response.MeishiList.AddRange(tx.All<UserMeishi>()
                .Select(row => context.Render(row.Number)!)
                .OrderBy(card => card.Order)
                .ThenBy(card => card.Number));
            return response;
        });

        dispatcher.Map<MeishiUpdateRequest>("/client.api.Meishi/Update", (request, tx) =>
        {
            if (request.Number <= 0)
            {
                throw GameErrorException.Invalid($"meishi number {request.Number}");
            }
            var publicUserId = tx.Single<User>().PublicUserId;
            var layout = BuildLayout(tx, request, publicUserId);
            tx.PutLocal(LayoutTable, layout, request.Number);
            tx.Put(BuildRow(request, layout));
            Counters.Increment(tx, CountType.MeishiUpdate);
            return null;
        });

        dispatcher.Map<MeishiSetRequest>("/client.api.Meishi/Set", (request, tx) =>
        {
            _ = tx.Find<UserMeishi>(request.Number) ?? throw GameErrorException.NotFound($"meishi {request.Number}");
            var profile = tx.Single<UserProfile>();
            profile.SelectedMeishiNumber = request.Number;
            tx.Put(profile);
            return null;
        });

        dispatcher.Map<MeishiDeleteRequest>("/client.api.Meishi/Delete", (request, tx) =>
        {
            var meishi = tx.Find<UserMeishi>(request.Number) ?? throw GameErrorException.NotFound($"meishi {request.Number}");
            if (tx.Single<UserProfile>().SelectedMeishiNumber == request.Number)
            {
                throw GameErrorException.Invalid($"meishi {request.Number} is selected");
            }
            tx.Delete(meishi);
            foreach (var movie in tx.All<UserMovie>().Where(m => m.MeishiNumber == request.Number).ToList())
            {
                tx.Delete(movie);
            }
            tx.DeleteLocal(LayoutTable, request.Number);
            return null;
        });
    }

    public static int SeedLayouts(UserTransaction tx, ReplayStore replay)
    {
        if (tx.AllLocal<MeishiListResponse.Types.MeishiInfo>(LayoutTable).Count > 0
            || replay.Find(MeishiList) is not MeishiListResponse recorded)
        {
            return 0;
        }
        var seeded = 0;
        foreach (var card in recorded.MeishiList)
        {
            if (tx.Find<UserMeishi>(card.Number) is not null)
            {
                tx.PutLocal(LayoutTable, card, card.Number);
                seeded++;
            }
        }
        return seeded;
    }

    public static void SetCardImage(UserTransaction tx, int number, string imageId)
    {
        if (tx.Find<UserMeishi>(number) is not { } row)
        {
            return;
        }
        row.ImagePath = CardImagePath(tx.Single<User>().PublicUserId, number, imageId);
        tx.Put(row);
        if (tx.FindLocal<MeishiListResponse.Types.MeishiInfo>(LayoutTable, number) is { Meishi: not null } layout)
        {
            layout.Meishi.ImagePath = row.ImagePath;
            tx.PutLocal(LayoutTable, layout, number);
        }
    }

    private static string CardImagePath(string publicUserId, int number, string imageId) => $"meishi/{publicUserId}/{number}/{imageId}.jpg";

    public static Common.SimpleProfile Simple(UserTransaction tx, ReplayStore replay, MasterStore master)
    {
        var context = new CardContext(tx, replay, master);
        return new Common.SimpleProfile
        {
            PublicUserId = context.PublicUserId,
            Name = context.Profile.Name,
            Level = context.ProducerLevel,
            LastLoginTime = tx.Now.ToUnixTimeMilliseconds(),
            Comment = context.Profile.Comment,
            BadgeId = context.Profile.BadgeId,
            Meishi = context.Render(context.Profile.SelectedMeishiNumber)?.Meishi,
        };
    }

    public static Common.SimpleProfile Self(UserTransaction tx, ReplayStore replay, MasterStore master)
    {
        var context = new CardContext(tx, replay, master);
        return new Common.SimpleProfile
        {
            PublicUserId = context.PublicUserId,
            Name = context.Profile.Name,
            Level = context.ProducerLevel,
            LastLoginTime = tx.Now.ToUnixTimeMilliseconds(),
            Comment = context.Profile.Comment,
            BadgeId = context.Profile.BadgeId,
            Meishi = context.Render(context.Profile.SelectedMeishiNumber)?.Meishi ?? new Common.Meishi { PublicUserId = context.PublicUserId, MeishiBase = new Common.MeishiBase() },
        };
    }

    private static ProfileGetResponse BuildProfile(CardContext context)
    {
        var tx = context.Transaction;
        var profile = tx.Single<UserProfile>();
        var response = context.RecordedProfile?.Clone() ?? new ProfileGetResponse();
        response.PublicUserId = context.PublicUserId;
        response.ProducerLevel = context.ProducerLevel;
        response.Name = profile.Name;
        response.Comment = profile.Comment;
        response.Birthday = new ProfileBirthday { Month = profile.BornMonth, Day = profile.BornDay };
        response.BadgeId = profile.BadgeId;
        response.TotalFanCount = profile.TotalFanCount;
        response.MaxPvpRateUnitPower = profile.MaxPvpRateUnitPower;
        response.MaxCompetitionDeckPower = profile.MaxCompetitionDeckPower;
        response.PvpRateGrade = tx.Single<UserPvpRate>().BestGrade;
        response.Followable = false;
        response.SupportCard = tx.Find<UserSupportCard>(profile.SupportCardId) is { } supportCard
            ? new Common.SupportCard { Id = supportCard.SupportCardId, Level = supportCard.Level, LevelLimitRank = supportCard.LevelLimitRank }
            : null;
        response.Memory = tx.Find<UserMemory>(profile.UserMemoryId) is { } memory
            ? MessageCopy.ByName(memory, new Common.Memory())
            : null;
        response.Meishi = context.Render(profile.SelectedMeishiNumber)?.Meishi;
        response.CommonResponse = null;
        return response;
    }

    private static MeishiListResponse.Types.MeishiInfo BuildLayout(UserTransaction tx, MeishiUpdateRequest request, string publicUserId)
    {
        var source = request.MeishiBase ?? new MeishiUpdateRequest.Types.MeishiBase();
        RequireMedia(tx, source.UserMemoryId, source.UserPhotoId);
        var meishi = new Common.Meishi
        {
            MeishiBase = new Common.MeishiBase
            {
                LayoutNumber = source.LayoutNumber,
                Vertical = source.Vertical,
                BeforeIdolCardId = source.BeforeIdolCardId,
                AfterIdolCardId = source.AfterIdolCardId,
                SupportCardId = source.SupportCardId,
                MeishiBaseAssetId = source.MeishiBaseAssetId,
                UserMemoryId = source.UserMemoryId,
                UserPhotoId = source.UserPhotoId,
                UserMovieId = source.UserMovieId,
                MeishiBaseColorId = source.MeishiBaseColorId,
                BeforeIdolCardSkinId = source.BeforeIdolCardSkinId,
                AfterIdolCardSkinId = source.AfterIdolCardSkinId,
            },
            Timeline = request.Timeline,
            ImagePath = request.MeishiImageId.Length > 0 ? CardImagePath(publicUserId, request.Number, request.MeishiImageId) : "",
        };
        foreach (var item in request.Objects)
        {
            RequireMedia(tx, item.UserMemoryId, item.UserPhotoId);
            meishi.Objects.Add(new Common.MeishiObject
            {
                Type = item.ObjectType,
                Vertical = item.Vertical,
                DisplayPublicUserId = item.DisplayPublicUserId,
                DisplayPvpRateGrade = item.DisplayPvpRateGrade,
                DisplayProducerLevel = item.DisplayProducerLevels,
                DisplayFanCount = item.DisplayFanCounts,
                DisplayComment = item.DisplayComment,
                AchievementId = item.AchievementId,
                MeishiIllustrationAssetId = item.MeishiIllustrationAssetId,
                IdolCardSkinId = item.IdolCardSkinId,
                SupportCardId = item.SupportCardId,
                ProduceCardId = item.ProduceCardId,
                ProduceItemId = item.ProduceItemId,
                ProduceDrinkId = item.ProduceDrinkId,
                UserPhotoId = item.UserPhotoId,
                UserMemoryId = item.UserMemoryId,
                UserMovieId = item.UserMovieId,
                MeishiBaseAssetId = item.MeishiBaseAssetId,
                MeishiTextColorId = item.MeishiTextColorId,
                PositionX = item.PositionX,
                PositionY = item.PositionY,
                Size = item.Size,
                Lock = item.Lock,
                Background = item.Background,
                Layer = item.Layer,
                Metadata = item.Metadata,
            });
        }
        return new MeishiListResponse.Types.MeishiInfo { Number = request.Number, Order = request.Order, Meishi = meishi };
    }

    private static UserMeishi BuildRow(MeishiUpdateRequest request, MeishiListResponse.Types.MeishiInfo layout)
    {
        var source = layout.Meishi.MeishiBase;
        var row = new UserMeishi
        {
            Number = request.Number,
            ImagePath = layout.Meishi.ImagePath,
            Timeline = request.Timeline,
            BaseLayoutNumber = source.LayoutNumber,
            BaseUserMemoryId = source.UserMemoryId,
            BaseUserPhotoId = source.UserPhotoId,
            BaseUserMovieId = source.UserMovieId,
        };
        row.UseUserMemoryIds.AddRange(new[] { source.UserMemoryId }.Concat(layout.Meishi.Objects.Select(o => o.UserMemoryId)).Where(id => id.Length > 0).Distinct());
        row.UseUserPhotoIds.AddRange(new[] { source.UserPhotoId }.Concat(layout.Meishi.Objects.Select(o => o.UserPhotoId)).Where(id => id.Length > 0).Distinct());
        row.UseUserMovieIds.AddRange(new[] { source.UserMovieId }.Concat(layout.Meishi.Objects.Select(o => o.UserMovieId)).Where(id => id.Length > 0).Distinct());
        return row;
    }

    private static void RequireMedia(UserTransaction tx, string userMemoryId, string userPhotoId)
    {
        if (userMemoryId.Length > 0 && tx.Find<UserMemory>(userMemoryId) is null)
        {
            throw GameErrorException.NotFound($"memory {userMemoryId}");
        }
        if (userPhotoId.Length > 0 && tx.Find<UserPhoto>(userPhotoId) is null)
        {
            throw GameErrorException.NotFound($"photo {userPhotoId}");
        }
    }

    private sealed class CardContext(UserTransaction tx, ReplayStore replay, MasterStore master)
    {
        private UserProfile? _profile;
        private ProfileGetResponse? _recordedProfile;
        private bool _recordedProfileLoaded;

        public UserTransaction Transaction => tx;

        public string PublicUserId { get; } = tx.Single<User>().PublicUserId;

        public UserProfile Profile => _profile ??= tx.Single<UserProfile>();

        public ProfileGetResponse? RecordedProfile
        {
            get
            {
                if (!_recordedProfileLoaded)
                {
                    _recordedProfile = replay.FindExact(ProfileGet, new ProfileGetRequest { PublicUserId = PublicUserId }) as ProfileGetResponse;
                    _recordedProfileLoaded = true;
                }
                return _recordedProfile;
            }
        }

        public int ProducerLevel
        {
            get
            {
                if (master.TableCount > 0)
                {
                    var exp = Profile.Exp;
                    return master.All<Campus.Common.Proto.Client.Master.ProducerLevel>()
                        .Where(level => level.TotalExp <= exp)
                        .Select(level => level.Level)
                        .DefaultIfEmpty(1)
                        .Max();
                }
                return RecordedProfile?.ProducerLevel ?? 1;
            }
        }

        public bool IsSelf(string publicUserId)
        {
            return publicUserId.Length == 0 || publicUserId == PublicUserId;
        }

        public MeishiListResponse.Types.MeishiInfo? Render(int number)
        {
            var row = tx.Find<UserMeishi>(number);
            if (row is null)
            {
                return null;
            }
            var card = tx.FindLocal<MeishiListResponse.Types.MeishiInfo>(LayoutTable, number)
                ?? new MeishiListResponse.Types.MeishiInfo
                {
                    Number = number,
                    Order = number,
                    Meishi = new Common.Meishi
                    {
                        MeishiBase = new Common.MeishiBase { LayoutNumber = row.BaseLayoutNumber, UserMemoryId = row.BaseUserMemoryId, UserPhotoId = row.BaseUserPhotoId, UserMovieId = row.BaseUserMovieId },
                        ImagePath = row.ImagePath,
                        Timeline = row.Timeline,
                    },
                };
            var meishi = card.Meishi ??= new Common.Meishi();
            meishi.PublicUserId = PublicUserId;
            var source = meishi.MeishiBase ??= new Common.MeishiBase();
            source.ImagePath = ImagePath(source.UserMemoryId, source.UserPhotoId);
            foreach (var item in meishi.Objects)
            {
                Fill(item);
            }
            return card;
        }

        private void Fill(Common.MeishiObject item)
        {
            item.Achievement = item.Type == MeishiObjectType.Achievement
                ? new Common.Achievement { AchievementId = item.AchievementId }
                : new Common.Achievement();
            switch (item.Type)
            {
                case MeishiObjectType.UserName:
                    item.UserName = Profile.Name;
                    break;
                case MeishiObjectType.Comment:
                    item.Comment = Profile.Comment;
                    break;
                case MeishiObjectType.PublicUserId:
                    item.PublicUserId = PublicUserId;
                    break;
                case MeishiObjectType.ProducerLevel:
                    item.ProducerLevel = ProducerLevel;
                    break;
                case MeishiObjectType.TotalFanCount:
                    item.FanCount = Profile.TotalFanCount;
                    break;
                case MeishiObjectType.PvpRateGrade:
                    item.Grade = tx.Single<UserPvpRate>().Grade;
                    break;
                case MeishiObjectType.Memory:
                case MeishiObjectType.Photo:
                    item.ImagePath = ImagePath(item.UserMemoryId, item.UserPhotoId);
                    break;
            }
        }

        private string ImagePath(string userMemoryId, string userPhotoId)
        {
            if (userMemoryId.Length > 0)
            {
                return tx.Find<UserMemory>(userMemoryId)?.ImagePath is { Length: > 0 } path ? path : $"album/{PublicUserId}/{userMemoryId}.jpg";
            }
            if (userPhotoId.Length > 0)
            {
                return tx.Find<UserPhoto>(userPhotoId)?.ImagePath ?? "";
            }
            return "";
        }
    }
}
