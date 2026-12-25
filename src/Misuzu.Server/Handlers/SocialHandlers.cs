using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Social;
using Misuzu.Server.State;

namespace Misuzu.Server.Handlers;

public static class SocialHandlers
{
    private const string NoticeGet = "/client.api.Notice/Get";

    public static void Register(GrpcDispatcher dispatcher, ReplayStore replay, Friends friends)
    {
        dispatcher.Map<Empty>("/client.api.Friend/List", (_, tx) => friends.List(tx));
        dispatcher.Map<Empty>("/client.api.Friend/ListSuggestion", (_, tx) => friends.ListSuggestion(tx));
        Do<FriendFollowRequest>("/client.api.Friend/Follow", (request, tx) => friends.FollowPlayer(tx, request.PublicUserId));
        Do<FriendUnFollowRequest>("/client.api.Friend/UnFollow", (request, tx) => friends.Unfollow(tx, request.PublicUserIds));
        Do<FriendDeleteFollowerRequest>("/client.api.Friend/DeleteFollower", (request, tx) => friends.DeleteFollowers(tx, request.PublicUserIds));
        dispatcher.Map<Empty>("/client.api.Meishi/ListFollow", (_, tx) => friends.Cards(tx));
        Do<MeishiFollowRequest>("/client.api.Meishi/Follow", (request, tx) => friends.FollowCard(tx, request.PublicUserId));
        Do<MeishiUnfollowRequest>("/client.api.Meishi/Unfollow", (request, tx) => friends.UnfollowCards(tx, request.PublicUserIds));
        dispatcher.Map<Empty>("/client.api.UserBlock/ListBlock", (_, tx) => friends.Blocks(tx));
        Do<UserBlockBlockRequest>("/client.api.UserBlock/Block", (request, tx) => friends.Block(tx, request.PublicUserId));
        Do<UserBlockUnblockRequest>("/client.api.UserBlock/Unblock", (request, tx) => friends.Unblock(tx, request.PublicUserId));

        dispatcher.Map<Empty>("/client.api.Notice/ListAll", (_, _) =>
        {
            var response = new NoticeListAllResponse();
            foreach (var info in Notices(replay))
            {
                (info.Category switch
                {
                    NoticeCategory.Bug => response.BugList,
                    NoticeCategory.Pr => response.PrList,
                    _ => response.InfoList,
                }).Add(info);
            }
            return response;
        });
        dispatcher.Map<NoticeFetchListRequest>("/client.api.Notice/FetchList", (_, _) => new NoticeFetchListResponse());
        dispatcher.Map<NoticeGetRequest>(NoticeGet, (request, tx) => new NoticeGetResponse
        {
            Info = Notices(replay).FirstOrDefault(n => n.Id == request.Id)
                ?? new NoticeInfo { Id = request.Id, Title = request.Id, Category = NoticeCategory.Info, StartTime = tx.Now.ToUnixTimeMilliseconds() },
        });
        Do<NoticeUpdateCategoryTimeRequest>("/client.api.Notice/UpdateCategoryTime", (request, tx) =>
        {
            foreach (var category in request.Categories)
            {
                var type = category switch
                {
                    NoticeCategory.Info => TimeType.NoticeInfoViewedTime,
                    NoticeCategory.Bug => TimeType.NoticeBugViewedTime,
                    NoticeCategory.Pr => TimeType.NoticePrviewedTime,
                    _ => throw GameErrorException.Invalid($"notice category {category}"),
                };
                tx.Put(new UserTime { TimeType = type, DataOfTime = tx.Now.ToUnixTimeMilliseconds() });
            }
        });
        Do<NoticeUpdateDetailTimeRequest>("/client.api.Notice/UpdateDetailTime", (_, _) => { });
        dispatcher.Map<StartupListNotificationsRequest>("/client.api.Startup/ListNotifications", (_, _) => new StartupListNotificationsResponse());

        Do<MovieCreateRequest>("/client.api.Movie/Create", (request, tx) =>
        {
            if (request.UserMovieId.Length == 0 || tx.Find<UserMovie>(request.UserMovieId) is not null)
            {
                throw GameErrorException.Invalid($"movie id {request.UserMovieId} is empty or already used");
            }
            tx.Put(new UserMovie { UserMovieId = request.UserMovieId, MeishiNumber = request.MeishiNumber, MoviePath = MoviePath(tx, request.UserMovieId, 0) });
        });
        Do<MovieRetakeRequest>("/client.api.Movie/Retake", (request, tx) =>
        {
            var movie = tx.Find<UserMovie>(request.UserMovieId) ?? throw GameErrorException.NotFound($"movie {request.UserMovieId}");
            movie.RetakeCount++;
            movie.MoviePath = MoviePath(tx, movie.UserMovieId, movie.RetakeCount);
            tx.Put(movie);
            if (request.MeishiImageId.Length > 0)
            {
                ProfileHandlers.SetCardImage(tx, movie.MeishiNumber, request.MeishiImageId);
            }
        });
        Do<MovieDeleteRequest>("/client.api.Movie/Delete", (request, tx) =>
        {
            foreach (var id in request.UserMovieIds)
            {
                if (tx.Find<UserMovie>(id) is { } movie)
                {
                    tx.Delete(movie);
                }
            }
        });

        void Do<T>(string path, Action<T, UserTransaction> action) where T : class, Google.Protobuf.IMessage<T>, new()
        {
            dispatcher.Map<T>(path, (request, tx) =>
            {
                action(request, tx);
                return null;
            });
        }
    }

    private static List<NoticeInfo> Notices(ReplayStore replay)
    {
        return replay.Every(NoticeGet).OfType<NoticeGetResponse>().Where(r => r.Info is not null)
            .GroupBy(r => r.Info.Id, StringComparer.Ordinal)
            .Select(g =>
            {
                var info = g.Last().Info.Clone();
                info.IsNew = false;
                info.Noti = false;
                return info;
            })
            .OrderByDescending(i => i.StartTime).ToList();
    }

    private static string MoviePath(UserTransaction tx, string id, int count) => $"movie/{tx.Single<User>().PublicUserId}/{id}_{count}.mp4";
}
