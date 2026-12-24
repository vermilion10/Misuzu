using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;
using Season = Campus.Common.Proto.Client.Api.RefineTopResponse.Types.Refine;

namespace Misuzu.Server.Refine;

public sealed class RefineRun(UserTransaction transaction, MasterStore master, RefineSeasons seasons, Season season, UserRefineProgress progress, Random random)
{
    private const string StateTable = "RefineRun";
    private const string UuidKey = "uuid";

    private List<UserRefineProgressProduceCard>? _cards;
    private List<UserRefineProgressSubProduceCard>? _subCards;

    public UserTransaction Transaction => transaction;

    public MasterStore Master => master;

    public RefineSeasons Seasons => seasons;

    public Season Season => season;

    public UserRefineProgress Progress => progress;

    public Random Random => random;

    public string Key => RefineSeasons.ContentKey(season);

    public Master.RefineSetting Setting => seasons.Setting(season);

    public List<ProduceEffectResult> EffectResults { get; } = [];

    public List<UserRefineProgressProduceCard> Cards => _cards ??= transaction.All<UserRefineProgressProduceCard>().OrderBy(c => c.Number).ToList();

    public List<UserRefineProgressSubProduceCard> SubCards => _subCards ??= transaction.All<UserRefineProgressSubProduceCard>().OrderBy(c => c.Number).ToList();

    public UserRefineProgressSectionStep Step => transaction.Find<UserRefineProgressSectionStep>(progress.SectionNumber, progress.SectionStepNumber)
        ?? throw GameErrorException.Invalid($"no refine step {progress.SectionNumber}-{progress.SectionStepNumber}");

    public bool IsLastSection => progress.SectionNumber >= season.Sections.Count;

    public static bool IsActive(UserRefineProgress progress) => progress.StatusType is not (RefineProgressStatusType.Unknown or RefineProgressStatusType.Finished);

    public static string Uuid(UserTransaction tx) => tx.FindLocal<StringValue>(StateTable, UuidKey)?.Value ?? "";

    public static string NewUuid(UserTransaction tx)
    {
        var uuid = Guid.NewGuid().ToString();
        tx.PutLocal(StateTable, new StringValue { Value = uuid }, UuidKey);
        return uuid;
    }

    public int Counter(string key) => transaction.FindLocal<Int32Value>(StateTable, key)?.Value ?? 0;

    public void SetCounter(string key, int value) => transaction.PutLocal(StateTable, new Int32Value { Value = value }, key);

    public List<UserRefineProgressProduceCard> Deck() => Cards.Where(c => !c.Deleted).ToList();

    public UserRefineProgressProduceCard DeckCard(int index)
    {
        var deck = Deck();
        return index >= 0 && index < deck.Count ? deck[index] : throw GameErrorException.Invalid($"no refine deck card at {index}");
    }

    public UserRefineProgressProduceCard AddCard(ProduceCard card)
    {
        var row = new UserRefineProgressProduceCard { Number = Cards.Select(c => c.Number).DefaultIfEmpty(0).Max() + 1, ProduceCardId = card.Id, UpgradeCount = card.UpgradeCount, ProduceCardSkinId = card.ProduceCardSkinId };
        row.Customizes.AddRange(card.Customizes);
        row.FreeCustomizes.AddRange(card.FreeCustomizes);
        Cards.Add(row);
        transaction.Put(row);
        return row;
    }

    public UserRefineProgressSubProduceCard AddSubCard(ProduceCard card)
    {
        var row = new UserRefineProgressSubProduceCard { Number = SubCards.Select(c => c.Number).DefaultIfEmpty(0).Max() + 1, ProduceCardId = card.Id, UpgradeCount = card.UpgradeCount, ProduceCardSkinId = card.ProduceCardSkinId };
        row.Customizes.AddRange(card.Customizes);
        row.FreeCustomizes.AddRange(card.FreeCustomizes);
        SubCards.Add(row);
        transaction.Put(row);
        return row;
    }

    public void RemoveSubCard(UserRefineProgressSubProduceCard card)
    {
        SubCards.Remove(card);
        transaction.Delete(card);
    }

    public void DeleteCard(UserRefineProgressProduceCard card)
    {
        card.Deleted = true;
        transaction.Put(card);
    }

    public static ProduceCard Card(UserRefineProgressProduceCard row)
    {
        var card = new ProduceCard { Id = row.ProduceCardId, UpgradeCount = row.UpgradeCount, ProduceCardSkinId = row.ProduceCardSkinId };
        card.Customizes.AddRange(row.Customizes);
        card.FreeCustomizes.AddRange(row.FreeCustomizes);
        return card;
    }

    public static ProduceCard Card(UserRefineProgressSubProduceCard row)
    {
        var card = new ProduceCard { Id = row.ProduceCardId, UpgradeCount = row.UpgradeCount, ProduceCardSkinId = row.ProduceCardSkinId };
        card.Customizes.AddRange(row.Customizes);
        card.FreeCustomizes.AddRange(row.FreeCustomizes);
        return card;
    }

    public bool CanUpgrade(UserRefineProgressProduceCard card)
    {
        return card.UpgradeCount == 0 && master.Find<Master.ProduceCard>(card.ProduceCardId, 1) is not null;
    }

    public int Seed() => random.Next(1, int.MaxValue);

    public T Pick<T>(IReadOnlyList<T> pool) => pool[random.Next(pool.Count)];

    public bool GrantItem(string produceItemId)
    {
        if (progress.ProduceItems.Any(i => i.ProduceItemId == produceItemId))
        {
            return false;
        }
        progress.ProduceItems.Add(new UserRefineProgress.Types.ProduceItem { ProduceItemId = produceItemId });
        return true;
    }

    public bool GrantDrink(string produceDrinkId)
    {
        if (progress.ProduceDrinkIds.Count >= Setting.ProduceDrinkLimitCount)
        {
            return false;
        }
        progress.ProduceDrinkIds.Add(produceDrinkId);
        return true;
    }

    public ProduceRewardResult? Grant(ProduceRewardResult reward)
    {
        switch (reward.ResourceType)
        {
            case ProduceResourceType.ProduceCard:
                var card = new ProduceCard { Id = reward.ResourceId, UpgradeCount = reward.ResourceLevel };
                card.Customizes.AddRange(reward.Customizes);
                AddCard(card);
                Track(MissionType.IncrementRefineGetProduceCardCount, 1, reward.ResourceId);
                break;
            case ProduceResourceType.ProduceItem:
                if (!GrantItem(reward.ResourceId))
                {
                    return null;
                }
                Track(MissionType.IncrementRefineGetProduceItemCount, 1, reward.ResourceId);
                break;
            case ProduceResourceType.ProduceDrink:
                if (!GrantDrink(reward.ResourceId))
                {
                    return null;
                }
                Track(MissionType.IncrementRefineGetProduceDrinkCount, 1, reward.ResourceId);
                break;
            default:
                return null;
        }
        return reward.Clone();
    }

    public void Spend(int price)
    {
        if (price < 0 || progress.ProducePoint < price)
        {
            throw GameErrorException.Invalid($"refine P-points {progress.ProducePoint} are below {price}");
        }
        progress.ProducePoint -= price;
    }

    public void SpendReroll()
    {
        if (progress.RemainingRewardRerollCount <= 0)
        {
            throw GameErrorException.Invalid("no refine reward rerolls left");
        }
        progress.RemainingRewardRerollCount--;
    }

    public void Track(MissionType type, long amount, string? resourceId = null)
    {
        transaction.Track(type, amount, [season.RefineId], [progress.CharacterId], resourceId is null ? [] : [resourceId]);
    }

    public void Queue(RefineActionType type, string suffix = "")
    {
        progress.Actions.Add(new RefineAction { ActionType = type, ActionId = suffix.Length == 0 ? "" : $"refine_action_present-{Key}-section_{progress.SectionNumber:00}-{suffix}" });
        progress.ActionStatusType = RefineActionStatusType.Start;
    }

    public void RequireAction(RefineActionType type, RefineActionStatusType status)
    {
        if (progress.Actions.Count == 0 || progress.Actions[0].ActionType != type || progress.ActionStatusType != status)
        {
            throw GameErrorException.Invalid($"refine action {type} {status} while {progress.Actions.FirstOrDefault()?.ActionType} {progress.ActionStatusType}");
        }
    }

    public void FinishAction()
    {
        progress.Actions.RemoveAt(0);
        progress.ActionStatusType = progress.Actions.Count > 0 ? RefineActionStatusType.Start : RefineActionStatusType.Unknown;
    }

    public void Require(RefineProgressStatusType status)
    {
        if (progress.StatusType != status)
        {
            throw GameErrorException.Invalid($"refine call for {status} while {progress.StatusType}");
        }
    }

    public void Require(RefineStepLessonStatusType status)
    {
        if (progress.LessonStatusType != status)
        {
            throw GameErrorException.Invalid($"refine lesson call for {status} while {progress.LessonStatusType}");
        }
    }

    public void Require(RefineStepAuditionStatusType status)
    {
        if (progress.AuditionStatusType != status)
        {
            throw GameErrorException.Invalid($"refine audition call for {status} while {progress.AuditionStatusType}");
        }
    }

    public void RequireNoAction()
    {
        if (progress.Actions.Count > 0)
        {
            throw GameErrorException.Invalid($"refine action {progress.Actions[0].ActionType} is still open");
        }
    }

    public void DeleteRows<T>() where T : class, Google.Protobuf.IMessage<T> => transaction.DeleteAll(UserTables.For<T>());

    public void Save() => transaction.Put(progress);
}
