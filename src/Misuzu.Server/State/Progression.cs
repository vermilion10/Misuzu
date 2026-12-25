using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.State;

public static class Progression
{
    public static int Level(MasterStore master, long exp)
    {
        return master.All<Master.ProducerLevel>().Where(l => l.TotalExp <= exp).Select(l => l.Level).DefaultIfEmpty(1).Max();
    }

    public static Common.RewardResult AddExp(UserTransaction tx, MasterStore master, long amount)
    {
        var profile = tx.Single<UserProfile>();
        var before = profile.Exp;
        SetExp(tx, master, profile, before + amount);
        return new Common.RewardResult { ResourceType = ResourceType.UserExp, Quantity = (int)amount, BeforeQuantity = before, AfterQuantity = profile.Exp };
    }

    public static void SetLevel(UserTransaction tx, MasterStore master, int level)
    {
        var levels = master.All<Master.ProducerLevel>().OrderBy(l => l.Level).ToList();
        var target = levels.FirstOrDefault(l => l.Level == level) ?? throw new ArgumentException($"producer level {level} does not exist (1-{levels[^1].Level})");
        var profile = tx.Single<UserProfile>();
        if (Level(master, profile.Exp) != level)
        {
            SetExp(tx, master, profile, target.TotalExp);
        }
    }

    public static bool IsReached(UserDearnessStory story) => story.SatisfyDearnessProduceConditionSet || story.Read;

    public static int BondLevel(UserTransaction tx, string characterId)
    {
        return tx.All<UserDearnessStory>().Where(s => s.CharacterId == characterId && IsReached(s)).Select(s => s.DearnessLevel).DefaultIfEmpty(0).Max();
    }

    public static int MaxBondLevel(MasterStore master, string characterId)
    {
        return master.All<Master.CharacterDearnessLevel>().Where(d => d.CharacterId == characterId).Select(d => d.DearnessLevel).DefaultIfEmpty(0).Max();
    }

    public static List<int> SetBondLevel(UserTransaction tx, MasterStore master, string characterId, int level)
    {
        var max = MaxBondLevel(master, characterId);
        if (max == 0)
        {
            throw new ArgumentException($"{characterId} has no bond levels");
        }
        if (level < 0 || level > max)
        {
            throw new ArgumentException($"{characterId} bond level must be 0-{max}");
        }
        var character = tx.Find<UserCharacter>(characterId) ?? new UserCharacter { CharacterId = characterId };
        foreach (var bond in master.All<Master.CharacterDearnessLevel>().Where(d => d.CharacterId == characterId && d.TrueEndAchievementProduceType != ProduceType.Unknown))
        {
            var has = character.TrueEndProduceTypes.Contains(bond.TrueEndAchievementProduceType);
            if (bond.DearnessLevel <= level && !has)
            {
                character.TrueEndProduceTypes.Add(bond.TrueEndAchievementProduceType);
            }
            else if (bond.DearnessLevel > level && has)
            {
                character.TrueEndProduceTypes.Remove(bond.TrueEndAchievementProduceType);
            }
        }
        tx.Put(character);
        foreach (var story in tx.All<UserDearnessStory>().Where(s => s.CharacterId == characterId && s.DearnessLevel > level).ToList())
        {
            if (story.ItemUnlocked)
            {
                story.SatisfyDearnessProduceConditionSet = false;
                story.Read = false;
                story.ReadTime = 0;
                tx.Put(story);
            }
            else
            {
                tx.Delete(story);
            }
        }
        var newlyRead = new List<int>();
        for (var n = 1; n <= level; n++)
        {
            var story = tx.Find<UserDearnessStory>(characterId, n) ?? new UserDearnessStory { CharacterId = characterId, DearnessLevel = n };
            if (!story.Read)
            {
                story.SatisfyDearnessProduceConditionSet = true;
                story.Read = true;
                story.ReadTime = tx.Now.ToUnixTimeMilliseconds();
                newlyRead.Add(n);
                tx.Put(story);
            }
        }
        var points = master.All<Master.CharacterDearnessLevel>().Where(d => d.CharacterId == characterId && d.DearnessLevel <= level).Select(d => d.DearnessPointThreshold).DefaultIfEmpty(0).Max();
        var next = master.All<Master.CharacterDearnessLevel>().Where(d => d.CharacterId == characterId && d.DearnessLevel > level && d.DearnessPointThreshold > points).Select(d => d.DearnessPointThreshold).DefaultIfEmpty(int.MaxValue).Min();
        if (character.DearnessPoint < points || character.DearnessPoint >= next)
        {
            character.DearnessPoint = points;
            tx.Put(character);
        }
        tx.MissionRefresh = true;
        return newlyRead;
    }

    public static IEnumerable<Common.Reward> BondRewards(MasterStore master, string characterId, int level)
    {
        return master.All<Master.CharacterDearnessLevel>().Where(d => d.CharacterId == characterId && d.DearnessLevel == level).SelectMany(d => d.Rewards);
    }

    public static void SyncTrueEnds(UserTransaction tx, MasterStore master)
    {
        var levels = tx.All<UserDearnessStory>().Where(IsReached).GroupBy(s => s.CharacterId).ToDictionary(g => g.Key, g => g.Max(s => s.DearnessLevel), StringComparer.Ordinal);
        foreach (var bond in master.All<Master.CharacterDearnessLevel>().Where(d => d.TrueEndAchievementProduceType != ProduceType.Unknown && levels.GetValueOrDefault(d.CharacterId) >= d.DearnessLevel))
        {
            var character = tx.Find<UserCharacter>(bond.CharacterId) ?? new UserCharacter { CharacterId = bond.CharacterId };
            if (!character.TrueEndProduceTypes.Contains(bond.TrueEndAchievementProduceType))
            {
                character.TrueEndProduceTypes.Add(bond.TrueEndAchievementProduceType);
                tx.Put(character);
            }
        }
    }

    public static void RecordTrueEnd(UserTransaction tx, string characterId, ProduceType type)
    {
        var character = tx.Find<UserCharacter>(characterId) ?? new UserCharacter { CharacterId = characterId };
        if (!character.TrueEndProduceTypes.Contains(type))
        {
            character.TrueEndProduceTypes.Add(type);
            tx.Put(character);
        }
        tx.MissionRefresh = true;
    }

    private static void SetExp(UserTransaction tx, MasterStore master, UserProfile profile, long exp)
    {
        var before = Level(master, profile.Exp);
        profile.Exp = Math.Max(0, exp);
        tx.Put(profile);
        var after = Level(master, profile.Exp);
        foreach (var level in master.All<Master.ProducerLevel>().Where(l => l.Level > before && l.Level <= after && l.Reward is not null).OrderBy(l => l.Level))
        {
            if (Grants.CanGrant(level.Reward.ResourceType))
            {
                Grants.Resource(tx, level.Reward.ResourceType, level.Reward.ResourceId, level.Reward.Quantity);
            }
        }
    }
}
