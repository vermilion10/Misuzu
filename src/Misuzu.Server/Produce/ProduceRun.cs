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
        _effectNumber++;
        var result = new ProduceEffectResult
        {
            EffectType = effect.ProduceEffectType,
            ProduceEffectId = effect.Id,
            Origin = origin,
            EffectValue = value,
        };
        result.EffectNumbers.Add(_effectNumber);
        result.EffectNumbers.Add(_effectNumber);
        EffectResults.Add(result);
        return result;
    }

    public int ParameterLimit => Produce.IdolCardParameterGrowthLimit;

    public void AddParameter(ProduceParameterType type, int amount)
    {
        var limit = ParameterLimit;
        switch (type)
        {
            case ProduceParameterType.Vocal:
                Progress.Vocal = Math.Clamp(Progress.Vocal + amount, 0, limit + Progress.VocalAdditionalLimit);
                break;
            case ProduceParameterType.Dance:
                Progress.Dance = Math.Clamp(Progress.Dance + amount, 0, limit + Progress.DanceAdditionalLimit);
                break;
            case ProduceParameterType.Visual:
                Progress.Visual = Math.Clamp(Progress.Visual + amount, 0, limit + Progress.VisualAdditionalLimit);
                break;
        }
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
