using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Daily;
using Misuzu.Server.State;

namespace Misuzu.Server.Handlers;

public static class BondHandlers
{
    public static void Register(GrpcDispatcher dispatcher, MasterStore master, Missions missions)
    {
        dispatcher.Map<StoryReadDearnessStoryRequest>("/client.api.Story/ReadDearnessStory", (request, tx) =>
        {
            var story = tx.Find<UserDearnessStory>(request.CharacterId, request.DearnessLevel)
                ?? throw GameErrorException.NotFound($"bond story {request.CharacterId} {request.DearnessLevel}");
            var response = new StoryReadDearnessStoryResponse { CharacterId = request.CharacterId, BeforeDearnessLevel = ReadLevel(tx, request.CharacterId) };
            if (story.ItemUnlocked && !Progression.IsReached(story))
            {
                if (!story.ItemRead)
                {
                    story.ItemRead = true;
                    tx.Put(story);
                }
            }
            else if (!story.Read)
            {
                story.Read = true;
                story.ReadTime = tx.Now.ToUnixTimeMilliseconds();
                tx.Put(story);
                foreach (var reward in Progression.BondRewards(master, request.CharacterId, request.DearnessLevel))
                {
                    response.RewardResults.Add(missions.GrantReward(tx, reward));
                }
                tx.MissionRefresh = true;
            }
            response.AfterDearnessLevel = ReadLevel(tx, request.CharacterId);
            return response;
        });
    }

    private static int ReadLevel(UserTransaction tx, string characterId)
    {
        return tx.All<UserDearnessStory>().Where(s => s.CharacterId == characterId && s.Read).Select(s => s.DearnessLevel).DefaultIfEmpty(0).Max();
    }
}
