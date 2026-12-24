using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public sealed class ProduceRun
{
    private List<UserProduceProgressSupportCard>? _supportCards;
    private List<UserProduceProgressMemory>? _memories;
    private List<UserProduceProgressProduceCard>? _deck;
    private int _effectNumber;
    private bool _numberBaseLoaded;
    private bool _grouping;
    private int? _groupStart;

    public ILogger? Logger { get; init; }

    public ProduceRun(UserTransaction transaction, MasterStore master, Random random, UserProduceProgress? progress = null)
    {
        Transaction = transaction;
        Master = master;
        Random = random;
        Progress = progress ?? transaction.Single<UserProduceProgress>();
    }

    public UserTransaction Transaction { get; }

    public MasterStore Master { get; }

    public Random Random { get; }

    public UserProduceProgress Progress { get; }

    public List<ProduceEffectResult> EffectResults { get; } = [];

    public bool IsActive => Progress.ProduceId.Length > 0 && Progress.Status != ProduceProgressStatus.Finished;

    public Master.Produce Produce => Master.Get<Master.Produce>(Progress.ProduceId);

    public Master.ProduceSetting Setting => Master.Get<Master.ProduceSetting>(Produce.ProduceSettingId);

    public List<UserProduceProgressSupportCard> SupportCards => _supportCards ??= Transaction.All<UserProduceProgressSupportCard>().OrderBy(r => r.Number).ToList();

    public List<UserProduceProgressMemory> Memories => _memories ??= Transaction.All<UserProduceProgressMemory>().OrderBy(r => r.Number).ToList();

    public List<UserProduceProgressProduceCard> Deck => _deck ??= Transaction.All<UserProduceProgressProduceCard>().OrderBy(r => r.Number).ToList();

    public List<UserProduceProgressProduceCard> ActiveDeck() => Deck.Where(c => !c.Deleted).OrderBy(c => c.Number).ToList();

    public int DrinkLimit => Setting.ProduceDrinkPossessLimit + Progress.ProduceDrinkPossessAdditionalCount;

    public UserProduceProgressProduceCard AddCard(string produceCardId, int upgradeCount, ProduceResourceOriginType origin, bool trigger = true)
    {
        var card = new UserProduceProgressProduceCard
        {
            Number = Deck.Count == 0 ? 1 : Deck.Max(c => c.Number) + 1,
            ProduceCardId = produceCardId,
            UpgradeCount = upgradeCount,
            OriginType = origin,
        };
        Deck.Add(card);
        Transaction.Put(card);
        if (trigger && Master.Find<Master.ProduceCard>(produceCardId, upgradeCount) is { } master)
        {
            SkillEngine.Fire(this, new TriggerContext(ProducePhaseType.GetProduceCard, Card: master), Logger);
        }
        return card;
    }

    public void UpgradeCard(UserProduceProgressProduceCard card)
    {
        card.UpgradeCount++;
        Transaction.Put(card);
        FireCard(ProducePhaseType.UpgradeProduceCard, card);
    }

    public void DeleteCard(UserProduceProgressProduceCard card)
    {
        card.Deleted = true;
        Transaction.Put(card);
        FireCard(ProducePhaseType.DeleteProduceCard, card);
    }

    private void FireCard(ProducePhaseType phase, UserProduceProgressProduceCard card)
    {
        if (Master.Find<Master.ProduceCard>(card.ProduceCardId, card.UpgradeCount) is { } master)
        {
            SkillEngine.Fire(this, new TriggerContext(phase, Card: master), Logger);
        }
    }

    public void SetSupportCards(IEnumerable<UserProduceProgressSupportCard> rows) => _supportCards = rows.ToList();

    public void SetMemories(IEnumerable<UserProduceProgressMemory> rows) => _memories = rows.ToList();

    public void SetDeck(IEnumerable<UserProduceProgressProduceCard> rows) => _deck = rows.ToList();

    public int Roll(int min, int max)
    {
        return max <= min ? min : Random.Next(min, max + 1);
    }

    public bool Chance(int permil)
    {
        return permil >= 1000 || (permil > 0 && Random.Next(1000) < permil);
    }

    public ProduceEffectResult AddEffectResult(Master.ProduceEffect effect, ProduceTriggerOrigin origin, int value)
    {
        if (!_numberBaseLoaded)
        {
            _numberBaseLoaded = true;
            var pending = Transaction.All<UserProduceProgressEffect>();
            _effectNumber = pending.Count == 0 ? 0 : pending.Max(e => e.Number);
        }
        _effectNumber++;
        if (_grouping)
        {
            _groupStart ??= _effectNumber;
        }
        var result = new ProduceEffectResult
        {
            EffectType = effect.ProduceEffectType,
            ProduceEffectId = effect.Id,
            Origin = origin,
            EffectValue = value,
        };
        result.EffectNumbers.Add(_groupStart ?? _effectNumber);
        result.EffectNumbers.Add(_effectNumber);
        EffectResults.Add(result);
        return result;
    }

    public void BeginGroup()
    {
        _grouping = true;
        _groupStart = null;
    }

    public void EndGroup()
    {
        _grouping = false;
        _groupStart = null;
    }

    public bool ResolvingQueue { get; set; }

    public void DiscardEffectResult(ProduceEffectResult result)
    {
        EffectResults.Remove(result);
    }

    public int ParameterLimit => Produce.IdolCardParameterGrowthLimit;

    public int AddParameter(ProduceParameterType type, int amount)
    {
        var limit = ParameterLimit;
        int before;
        int after;
        switch (type)
        {
            case ProduceParameterType.Vocal:
                before = Progress.Vocal;
                after = Progress.Vocal = amount < 0 ? Math.Max(0, before + amount) : Math.Clamp(before + amount, 0, Math.Max(before, limit + Progress.VocalAdditionalLimit));
                break;
            case ProduceParameterType.Dance:
                before = Progress.Dance;
                after = Progress.Dance = amount < 0 ? Math.Max(0, before + amount) : Math.Clamp(before + amount, 0, Math.Max(before, limit + Progress.DanceAdditionalLimit));
                break;
            case ProduceParameterType.Visual:
                before = Progress.Visual;
                after = Progress.Visual = amount < 0 ? Math.Max(0, before + amount) : Math.Clamp(before + amount, 0, Math.Max(before, limit + Progress.VisualAdditionalLimit));
                break;
            default:
                return 0;
        }
        return after - before;
    }

    public static (int Gain, int Bonus, int Extra) FitGrowth(int gain, int bonus, int extra, int applied)
    {
        var over = gain + bonus + extra - applied;
        var cut = Math.Min(extra, over); extra -= cut; over -= cut;
        cut = Math.Min(bonus, over); bonus -= cut; over -= cut;
        gain -= Math.Min(gain, over);
        return (gain, bonus, extra);
    }

    public int GrowthRate(ProduceParameterType type) => type switch
    {
        ProduceParameterType.Vocal => Progress.VocalGrowthRatePermil,
        ProduceParameterType.Dance => Progress.DanceGrowthRatePermil,
        ProduceParameterType.Visual => Progress.VisualGrowthRatePermil,
        _ => 0,
    };

    public int Parameter(ProduceParameterType type) => type switch
    {
        ProduceParameterType.Vocal => Progress.Vocal,
        ProduceParameterType.Dance => Progress.Dance,
        ProduceParameterType.Visual => Progress.Visual,
        _ => 0,
    };

    public void ChangeStamina(int amount)
    {
        Progress.Stamina = Math.Clamp(Progress.Stamina + amount, 0, Progress.MaxStamina);
    }

    public void SelectNextStep()
    {
        Progress.Status = ProduceProgressStatus.SelectNextStep;
        Progress.EffectStepType = ProduceStepType.Unknown;
        Progress.EffectStepId = "";
        Progress.ProduceNavigationNormalNumber = ProduceStarter.NavigationNumber(Master, Produce.ProduceNavigationNormalId, Random);
    }

    public void SaveProgress()
    {
        Transaction.Put(Progress);
    }

    public void SaveSupportCards()
    {
        foreach (var row in SupportCards)
        {
            Transaction.Put(row);
        }
    }

    public void SaveMemories()
    {
        foreach (var row in Memories)
        {
            Transaction.Put(row);
        }
    }
}
