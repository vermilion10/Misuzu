using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Produce;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Cards;

public sealed class MemoryMaker(MasterStore master, Random random, Images.GameImages? images = null)
{
    private const int CardSlots = 6;
    private const int MaxItems = 4;
    private const int FirstPlaceRating = 1700;
    private const int FirstPlaceStatBonus = 160;
    private const double StatRatingMultiplier = 2.1;
    private const int HifStatLimit = 3200;
    private const int HifMaxStars = 1110;
    private const int HifStatMultiplier = 2;
    private const double HifStarMultiplier = 7.5;
    private const double HifRound2StarBoost = 1.5;
    private const int HifRatingOffset = -2000;
    private const double MinShare = 0.15;
    private const int RollAttempts = 5000;

    private static readonly (int Base, double Multiplier)[] MidtermTiers =
        [(200000, 0), (60000, 0.001), (50000, 0.002), (40000, 0.003), (30000, 0.008), (20000, 0.05), (10000, 0.08), (0, 0.11)];

    private static readonly (int Base, double Multiplier)[] FinalTiers =
        [(2000000, 0), (600000, 0.001), (500000, 0.008), (300000, 0.01), (0, 0.015)];

    private static readonly (double Threshold, double Base, double Multiplier)[] HifRound1 =
        [(300000, 0, 0), (700000, 0, 0.01), (1000000, 4000, 0.003), (1200000, 4900, 0.002), (1400000, 5300, 0.001), (double.MaxValue, 5500, 0)];

    private static readonly (double Threshold, double Base, double Multiplier)[] HifRound2 =
        [(600000, 0, 0), (900000, 0, 0.004), (1500000, 1200, 0.008), (2000000, 6000, 0.002), (2400000, 7000, 0.001), (double.MaxValue, 7400, 0)];

    private static readonly (double Threshold, double Base, double Multiplier)[] HifStarGain =
        [(400000, 0, 0.0001875), (600000, 75, 0.000225), (1000000, 120, 0.000075), (double.MaxValue, 150, 0)];

    public enum Mode
    {
        FirstStar,
        Hif,
    }

    public sealed record Pick(string Id, bool Upgraded);

    public sealed record Scores(int Midterm, int Final, int Stars, int Round1, int Round2);

    public sealed record Custom(string IdolCardId, string? Mode, int Vocal, int Dance, int Visual, int Stamina, Scores Scores, IReadOnlyList<Pick> Cards, IReadOnlyList<string> Items);

    public sealed record Result(UserMemory Memory, Mode Mode, int Rating, Scores Scores);

    public sealed record Choice(string Id, string Name, string Rarity, int Evaluation, bool Match, bool Owned, bool Upgradable, string? Image);

    public static Mode ParseMode(string? mode)
    {
        return string.IsNullOrEmpty(mode) ? Mode.FirstStar
            : Enum.TryParse<Mode>(mode, true, out var parsed) ? parsed
            : throw GameErrorException.Invalid($"memory mode {mode}");
    }

    private static string ProduceIdFor(Mode mode) => mode == Mode.Hif ? "produce-008" : "produce-006";

    private static string GroupFor(Mode mode) => mode == Mode.Hif ? "produce_group-003" : "produce_group-001";

    private int StatLimit(Mode mode) => mode == Mode.Hif ? HifStatLimit : master.Find<Master.Produce>(ProduceIdFor(mode))?.IdolCardParameterGrowthLimit ?? 3000;

    public IReadOnlyList<Master.ProduceGrade> Grades(Mode mode) => master.All<Master.ProduceGrade>()
        .Where(g => g.ProduceGroupId == GroupFor(mode) && g.Grade >= ResultGrade.A)
        .OrderBy(g => g.Threshold)
        .ToList();

    public int Rating(Mode mode, int vocal, int dance, int visual, Scores scores)
    {
        var limit = StatLimit(mode);
        if (mode == Mode.Hif)
        {
            var total = new[] { vocal, dance, visual }.Sum(s => Math.Clamp(s, 0, limit));
            var boosted = (int)Math.Floor(Math.Ceiling(Piecewise(scores.Round2, HifStarGain)) * HifRound2StarBoost);
            var stars = Math.Clamp(scores.Stars, 0, HifMaxStars);
            var statStar = (int)Math.Floor(total * HifStatMultiplier + (boosted + stars) * HifStarMultiplier);
            var round1 = (int)Math.Floor(Piecewise(Math.Floor(scores.Round1 / 1.2), HifRound1));
            var round2 = (int)Math.Floor(Piecewise(scores.Round2, HifRound2));
            return statStar + round1 + round2 + HifRatingOffset;
        }
        var stats = new[] { vocal, dance, visual }.Sum(s => Math.Min(s + FirstPlaceStatBonus, limit));
        return FirstPlaceRating + (int)Math.Floor(stats * StatRatingMultiplier) + Tiered(scores.Midterm, MidtermTiers) + Tiered(scores.Final, FinalTiers);
    }

    public ResultGrade GradeFor(Mode mode, int rating)
    {
        return master.All<Master.ProduceGrade>()
            .Where(g => g.ProduceGroupId == GroupFor(mode) && g.Threshold <= rating)
            .OrderByDescending(g => g.Threshold)
            .Select(g => g.Grade)
            .FirstOrDefault(ResultGrade.F);
    }

    public Result Random(UserTransaction tx, string idolCardId, Mode mode, ResultGrade? target)
    {
        var (owned, idol) = Idol(tx, idolCardId);
        if (target is { } wanted && Grades(mode).All(g => g.Grade != wanted))
        {
            throw GameErrorException.Invalid($"memory grade {wanted}");
        }
        var limit = StatLimit(mode);
        var minTotal = target is null ? limit * 4 / 3 : limit / 2;
        (int Vocal, int Dance, int Visual, Scores Scores, int Rating) roll = default;
        for (var attempt = 0; attempt < RollAttempts; attempt++)
        {
            var (vocal, dance, visual) = Stats(idol, random.Next(minTotal, limit * 3 + 1), limit, true);
            var scores = mode == Mode.Hif
                ? new Scores(0, 0, random.Next(300, HifMaxStars + 1), random.Next(200000, 1680001), random.Next(300000, 2400001))
                : new Scores(random.Next(5000, 150001), random.Next(50000, 1500001), 0, 0, 0);
            roll = (vocal, dance, visual, scores, Rating(mode, vocal, dance, visual, scores));
            if (target is null || GradeFor(mode, roll.Rating) == target)
            {
                break;
            }
            if (attempt == RollAttempts - 1)
            {
                throw GameErrorException.Invalid($"could not roll a {Label(target.Value)} memory for {idolCardId}");
            }
        }
        var grade = GradeFor(mode, roll.Rating);
        var memory = Start(owned, idol, grade);
        memory.Vocal = roll.Vocal;
        memory.Dance = roll.Dance;
        memory.Visual = roll.Visual;
        memory.Stamina = idol.ProduceStamina + random.Next(5, 13);
        var supports = OwnedSupports(tx);
        memory.ExamBattleProduceCards.AddRange(RandomCards(idol, supports));
        memory.ExamBattleProduceItemIds.AddRange(RandomItems(idol, supports));
        StartCard(memory);
        memory.Abilities.AddRange(Abilities(mode, idol.PlanType, grade));
        return Save(tx, memory, mode, roll.Rating, roll.Scores);
    }

    public Result Build(UserTransaction tx, Custom request)
    {
        var mode = ParseMode(request.Mode);
        var (owned, idol) = Idol(tx, request.IdolCardId);
        var limit = StatLimit(mode);
        var scores = request.Scores ?? new Scores(0, 0, 0, 0, 0);
        if (new[] { request.Vocal, request.Dance, request.Visual }.Any(s => s < 0 || s > limit))
        {
            throw GameErrorException.Invalid($"stats must be between 0 and {limit}");
        }
        if (request.Stamina is < 1 or > 99)
        {
            throw GameErrorException.Invalid("stamina must be 1 to 99");
        }
        if (new[] { scores.Midterm, scores.Final, scores.Stars, scores.Round1, scores.Round2 }.Any(v => v < 0))
        {
            throw GameErrorException.Invalid("scores cannot be negative");
        }
        var cards = CheckCards(idol, request.Cards);
        var items = CheckItems(idol, request.Items);
        var rating = Rating(mode, request.Vocal, request.Dance, request.Visual, scores);
        var grade = GradeFor(mode, rating);
        var memory = Start(owned, idol, grade);
        memory.Vocal = request.Vocal;
        memory.Dance = request.Dance;
        memory.Visual = request.Visual;
        memory.Stamina = request.Stamina;
        memory.ExamBattleProduceCards.AddRange(cards);
        memory.ExamBattleProduceItemIds.AddRange(items);
        StartCard(memory);
        memory.Abilities.AddRange(Abilities(mode, idol.PlanType, grade));
        return Save(tx, memory, mode, rating, scores);
    }

    public object Options(UserTransaction tx, string idolCardId, Mode mode)
    {
        var (_, idol) = Idol(tx, idolCardId);
        var style = Style(idol);
        var supports = OwnedSupports(tx);
        var limit = StatLimit(mode);
        var (vocal, dance, visual) = Stats(idol, mode == Mode.Hif ? 7000 : 5200, limit, false);
        return new
        {
            mode = mode.ToString(),
            statLimit = limit,
            idol = new
            {
                id = idol.Id,
                plan = idol.PlanType.ToString(),
                style = idol.ExamEffectType.ToString(),
                card = Option(Base(idol.ProduceCardId), style, supports, idol.CharacterId),
                items = new[] { idol.BeforeProduceItemId, idol.AfterProduceItemId }.Where(id => id.Length > 0).Select(id => ItemOption(master.Find<Master.ProduceItem>(id), style, supports)).OfType<Choice>(),
                defaults = new
                {
                    vocal,
                    dance,
                    visual,
                    stamina = idol.ProduceStamina + 8,
                    scores = mode == Mode.Hif ? new Scores(0, 0, 900, 1200000, 1800000) : new Scores(60000, 600000, 0, 0, 0),
                },
            },
            supportCards = SupportCards(idol).Select(c => Option(c, style, supports, idol.CharacterId)).OfType<Choice>().OrderByDescending(o => o.Owned).ThenByDescending(o => o.Match).ThenByDescending(o => o.Evaluation),
            produceCards = ProduceCards(idol).Select(c => Option(c, style, supports, idol.CharacterId)).OfType<Choice>().OrderByDescending(o => o.Match).ThenByDescending(o => o.Evaluation),
            items = SupportItems(idol).Concat(FreeItems(idol)).Select(i => ItemOption(i, style, supports)).OfType<Choice>().OrderByDescending(o => o.Owned).ThenByDescending(o => o.Match).ThenByDescending(o => o.Evaluation),
            grades = Grades(mode).Select(g => new { grade = g.Grade.ToString(), label = Label(g.Grade), threshold = g.Threshold }),
        };
    }

    public static string Label(ResultGrade grade)
    {
        var text = grade.ToString().ToUpperInvariant().Replace("PLUS", "+");
        return text.StartsWith("SSSSS", StringComparison.Ordinal) ? "S5" + text[5..]
            : text.StartsWith("SSSS", StringComparison.Ordinal) ? "S4" + text[4..]
            : text;
    }

    private (UserIdolCard Owned, Master.IdolCard Idol) Idol(UserTransaction tx, string idolCardId)
    {
        var owned = tx.Find<UserIdolCard>(idolCardId) ?? throw GameErrorException.NotFound($"idol card {idolCardId} is not owned");
        var idol = master.Find<Master.IdolCard>(idolCardId) ?? throw GameErrorException.NotFound($"idol card {idolCardId}");
        return (owned, idol);
    }

    private static Common.Memory Start(UserIdolCard owned, Master.IdolCard idol, ResultGrade grade)
    {
        return new Common.Memory
        {
            UserMemoryId = Guid.NewGuid().ToString(),
            Grade = grade,
            CharacterId = idol.CharacterId,
            IdolCardId = idol.Id,
            IdolCardSkinId = owned.IdolCardSkinId.Length > 0 ? owned.IdolCardSkinId : idol.OriginalIdolCardSkinId,
            PlanType = idol.PlanType,
            IdolCardLevelLimitRank = owned.LevelLimitRank,
            IdolCardPotentialRank = owned.PotentialRank,
            ProduceCardPhaseType = ProduceMemoryProduceCardPhaseType.ProduceStart,
            IsPrimaStella = owned.PrimaStellaUpgradedTime > 0,
        };
    }

    private Result Save(UserTransaction tx, Common.Memory memory, Mode mode, int rating, Scores scores)
    {
        memory.Power = MemoryRoll.Power(master, memory);
        var photos = tx.All<UserMemory>().Where(m => m.IdolCardId == memory.IdolCardId && m.ImagePath.Length > 0).Select(m => m.ImagePath).Distinct().ToList();
        if (photos.Count > 0)
        {
            memory.ImagePath = photos[random.Next(photos.Count)];
        }
        var row = new UserMemory
        {
            UserMemoryId = memory.UserMemoryId,
            NoProduceHistory = true,
            ImagePath = memory.ImagePath,
            Grade = memory.Grade,
            Power = memory.Power,
            ProduceId = ProduceIdFor(mode),
            CharacterId = memory.CharacterId,
            IdolCardId = memory.IdolCardId,
            IdolCardSkinId = memory.IdolCardSkinId,
            PlanType = memory.PlanType,
            IdolCardLevelLimitRank = memory.IdolCardLevelLimitRank,
            IdolCardPotentialRank = memory.IdolCardPotentialRank,
            ShotTime = tx.Now.ToUnixTimeMilliseconds(),
            ProduceCard = memory.ProduceCard?.Clone(),
            ProduceCardPhaseType = memory.ProduceCardPhaseType,
            Vocal = memory.Vocal,
            Dance = memory.Dance,
            Visual = memory.Visual,
            Stamina = memory.Stamina,
            EndingLiveType = mode == Mode.Hif ? ProduceLiveType.E : ProduceLiveType.TrueEnd,
            ProduceLiveType = mode == Mode.Hif ? ProduceLiveType.E : ProduceLiveType.TrueEnd,
            LiveIdolCardSkinId = memory.IdolCardSkinId,
            IsPrimaStella = memory.IsPrimaStella,
        };
        if (master.Find<Master.IdolCardSkin>(memory.IdolCardSkinId) is { } skin)
        {
            row.LiveCostumeId = skin.CostumeId;
            row.LiveCostumeHeadId = skin.CostumeHeadId;
        }
        row.Abilities.AddRange(memory.Abilities.Select(a => new UserMemory.Types.MemoryAbility { Id = a.Id, Level = a.Level }));
        row.ExamBattleProduceCards.AddRange(memory.ExamBattleProduceCards.Select(c => c.Clone()));
        row.ExamBattleProduceItemIds.AddRange(memory.ExamBattleProduceItemIds);
        tx.Put(row);
        return new Result(row, mode, rating, scores);
    }

    private void StartCard(Common.Memory memory)
    {
        var pool = memory.ExamBattleProduceCards.Skip(memory.ExamBattleProduceCards.Count > 2 ? 2 : 1).ToList();
        if (pool.Count > 0)
        {
            memory.ProduceCard = pool[random.Next(pool.Count)].Clone();
        }
    }

    private (int Vocal, int Dance, int Visual) Stats(Master.IdolCard idol, int total, int limit, bool jitter)
    {
        var weights = new[] { idol.ProduceVocalGrowthRatePermil, idol.ProduceDanceGrowthRatePermil, idol.ProduceVisualGrowthRatePermil }
            .Select(w => Math.Pow(Math.Max(1, w), 1.5) * (jitter ? 0.85 + random.NextDouble() * 0.3 : 1)).ToArray();
        var sum = weights.Sum();
        var shares = weights.Select(w => Math.Max(MinShare, w / sum)).ToArray();
        var scale = shares.Sum();
        var stats = shares.Select(s => Math.Min(limit, (int)Math.Round(total * s / scale))).ToArray();
        return (stats[0], stats[1], stats[2]);
    }

    private List<Common.ProduceCard> RandomCards(Master.IdolCard idol, HashSet<string> supports)
    {
        var style = Style(idol);
        var result = new List<Common.ProduceCard>();
        if (Base(idol.ProduceCardId) is { } own)
        {
            result.Add(Card(own.Id, random.NextDouble() < 0.85));
        }
        var supportPool = SupportCards(idol).ToList();
        var ownedPool = supportPool.Where(c => supports.Contains(c.OriginSupportCardId)).ToList();
        foreach (var pick in Draw(ownedPool.Count > 0 ? ownedPool : supportPool, 1, c => Weight(c.Evaluation, Matches(c.EffectGroupIds, style), c.Rarity == ProduceCardRarity.Ssr)))
        {
            result.Add(Card(pick.Id, random.NextDouble() < 0.7));
        }
        foreach (var pick in Draw(ProduceCards(idol).ToList(), CardSlots - result.Count, c => Weight(c.Evaluation, Matches(c.EffectGroupIds, style), c.Rarity == ProduceCardRarity.Ssr)))
        {
            result.Add(Card(pick.Id, random.NextDouble() < 0.85));
        }
        return result;
    }

    private List<string> RandomItems(Master.IdolCard idol, HashSet<string> supports)
    {
        var style = Style(idol);
        var result = new List<string>();
        if (idol.BeforeProduceItemId.Length > 0)
        {
            result.Add(idol.BeforeProduceItemId);
        }
        var pool = SupportItems(idol).ToList();
        var ownedPool = pool.Where(i => supports.Contains(i.OriginSupportCardId)).ToList();
        var count = random.Next(2, MaxItems);
        result.AddRange(Draw(ownedPool.Count >= count ? ownedPool : pool, count, i => Weight(i.Evaluation, Matches(i.EffectGroupIds, style), i.Rarity == ProduceItemRarity.Ssr)).Select(i => i.Id));
        return result;
    }

    private List<Common.ProduceCard> CheckCards(Master.IdolCard idol, IReadOnlyList<Pick> picks)
    {
        if (picks.Count is 0 or > CardSlots)
        {
            throw GameErrorException.Invalid($"a memory holds 1 to {CardSlots} skill cards");
        }
        if (picks.Select(p => p.Id).Distinct().Count() != picks.Count)
        {
            throw GameErrorException.Invalid("the same skill card cannot be used twice");
        }
        if (picks[0].Id != idol.ProduceCardId)
        {
            throw GameErrorException.Invalid("the first slot must be the idol card's own skill card");
        }
        var supportIds = SupportCards(idol).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var produceIds = ProduceCards(idol).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        for (var i = 1; i < picks.Count; i++)
        {
            var allowed = i == 1 ? supportIds : produceIds;
            if (!allowed.Contains(picks[i].Id))
            {
                throw GameErrorException.Invalid(i == 1
                    ? $"slot 2 must be a support card's skill card for this plan, not {picks[i].Id}"
                    : $"slot {i + 1} must be a produce skill card for this plan, not {picks[i].Id}");
            }
        }
        return picks.Select(p => Card(p.Id, p.Upgraded)).ToList();
    }

    private List<string> CheckItems(Master.IdolCard idol, IReadOnlyList<string> items)
    {
        if (items.Count is 0 or > MaxItems)
        {
            throw GameErrorException.Invalid($"a memory holds 1 to {MaxItems} P-items");
        }
        if (items.Distinct().Count() != items.Count)
        {
            throw GameErrorException.Invalid("the same P-item cannot be used twice");
        }
        var own = new[] { idol.BeforeProduceItemId, idol.AfterProduceItemId }.Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (own.Count > 0 && !own.Contains(items[0]))
        {
            throw GameErrorException.Invalid("the first P-item must be the idol card's own P-item");
        }
        var allowed = SupportItems(idol).Concat(FreeItems(idol)).Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in items.Skip(own.Count > 0 ? 1 : 0))
        {
            if (!allowed.Contains(id))
            {
                throw GameErrorException.Invalid($"P-item {id} cannot go in this memory");
            }
        }
        return items.ToList();
    }

    private IEnumerable<Master.ProduceCard> SupportCards(Master.IdolCard idol)
    {
        return BaseCards().Where(c => c.OriginSupportCardId.Length > 0 && c.OriginIdolCardId.Length == 0 && Plan(c.PlanType, idol));
    }

    private IEnumerable<Master.ProduceCard> ProduceCards(Master.IdolCard idol)
    {
        return BaseCards().Where(c => c.OriginSupportCardId.Length == 0 && c.OriginIdolCardId.Length == 0 && c.OriginPrimaStellaIdolCardId.Length == 0 && Plan(c.PlanType, idol)
            && c.Rarity is ProduceCardRarity.Ssr or ProduceCardRarity.Sr
            && !c.IsRestrict && !c.IsConversion && !c.IsInitial && !c.IsInitialDeckProduceCard && !c.IsLimited);
    }

    private IEnumerable<Master.ProduceCard> BaseCards()
    {
        return master.All<Master.ProduceCard>()
            .Where(c => c.UpgradeCount == 0 && c.Evaluation > 0 && !c.LibraryHidden && c.Category != ProduceCardCategory.Trouble)
            .GroupBy(c => c.Id)
            .Select(g => g.First());
    }

    private IEnumerable<Master.ProduceItem> SupportItems(Master.IdolCard idol)
    {
        return Items(idol).Where(i => i.OriginSupportCardId.Length > 0);
    }

    private IEnumerable<Master.ProduceItem> FreeItems(Master.IdolCard idol)
    {
        return Items(idol).Where(i => i.OriginSupportCardId.Length == 0);
    }

    private IEnumerable<Master.ProduceItem> Items(Master.IdolCard idol)
    {
        return master.All<Master.ProduceItem>()
            .Where(i => i.IsExamEffect && i.Evaluation > 0 && i.OriginIdolCardId.Length == 0 && Plan(i.PlanType, idol))
            .Where(i => !i.IsUpgraded && !i.IsChallenge && !i.IsHighScoreRush && !i.IsResearch && !i.IsEasy && !i.LibraryHidden && !i.IsLimited)
            .GroupBy(i => i.Id)
            .Select(g => g.First());
    }

    private Master.ProduceCard? Base(string produceCardId)
    {
        return master.All<Master.ProduceCard>().FirstOrDefault(c => c.Id == produceCardId && c.UpgradeCount == 0);
    }

    private Common.ProduceCard Card(string id, bool upgraded)
    {
        var canUpgrade = master.All<Master.ProduceCard>().Any(c => c.Id == id && c.UpgradeCount == 1);
        return new Common.ProduceCard { Id = id, UpgradeCount = upgraded && canUpgrade ? 1 : 0 };
    }

    private Choice? Option(Master.ProduceCard? card, string style, HashSet<string> supports, string characterId)
    {
        if (card is null)
        {
            return null;
        }
        return new Choice(card.Id, card.Name, card.Rarity.ToString().ToUpperInvariant(), card.Evaluation, Matches(card.EffectGroupIds, style),
            card.OriginSupportCardId.Length > 0 && supports.Contains(card.OriginSupportCardId),
            master.All<Master.ProduceCard>().Any(c => c.Id == card.Id && c.UpgradeCount == 1),
            images?.Known(card.IsCharacterAsset ? $"{card.AssetId}-{characterId}" : card.AssetId));
    }

    private Choice? ItemOption(Master.ProduceItem? item, string style, HashSet<string> supports)
    {
        if (item is null)
        {
            return null;
        }
        return new Choice(item.Id, item.Name, item.Rarity.ToString().ToUpperInvariant(), item.Evaluation, Matches(item.EffectGroupIds, style),
            item.OriginSupportCardId.Length > 0 && supports.Contains(item.OriginSupportCardId), false, images?.Known(item.AssetId));
    }

    private static HashSet<string> OwnedSupports(UserTransaction tx)
    {
        return tx.All<UserSupportCard>().Select(s => s.SupportCardId).ToHashSet(StringComparer.Ordinal);
    }

    private IEnumerable<T> Draw<T>(List<T> pool, int count, Func<T, double> weight)
    {
        var left = pool.ToList();
        for (var n = 0; n < count && left.Count > 0; n++)
        {
            var weights = left.Select(weight).ToArray();
            var roll = random.NextDouble() * weights.Sum();
            var index = 0;
            while (index < left.Count - 1 && (roll -= weights[index]) > 0)
            {
                index++;
            }
            yield return left[index];
            left.RemoveAt(index);
        }
    }

    private static double Weight(int evaluation, bool match, bool top)
    {
        return Math.Max(1, evaluation) * (match ? 4 : 1) * (top ? 2 : 1);
    }

    private IEnumerable<Common.MemoryAbility> Abilities(Mode mode, ProducePlanType plan, ResultGrade grade)
    {
        var group = GroupFor(mode);
        var planToken = plan == ProducePlanType.Common || mode == Mode.Hif ? "common" : plan.ToString().ToLowerInvariant();
        var count = mode == Mode.Hif ? 3 : random.Next(4, 6);
        var groups = master.All<Master.MemoryAbility>()
            .Where(a => a.Id.StartsWith("memory_ability-", StringComparison.Ordinal) && !a.IsUniqueActivation && a.Level == 1)
            .Where(a => a.ProduceGroupIds.Count == 0 || a.ProduceGroupIds.Contains(group))
            .Where(a => a.SkillId.StartsWith("p_memory_skill-common-", StringComparison.Ordinal) || a.SkillId.StartsWith($"p_memory_skill-{planToken}-", StringComparison.Ordinal))
            .GroupBy(a => BaseSkill(a.SkillId))
            .OrderBy(_ => random.Next())
            .Take(count)
            .ToList();
        var high = grade >= ResultGrade.Ssss ? 70 : grade >= ResultGrade.Sss ? 50 : grade >= ResultGrade.Ss ? 30 : grade >= ResultGrade.S ? 20 : 10;
        foreach (var skills in groups)
        {
            var roll = random.Next(100);
            var tier = roll < high ? "03" : roll < high + (100 - high) / 2 ? "02" : "01";
            var pick = skills.FirstOrDefault(a => Tier(a.SkillId) == tier) ?? skills.OrderByDescending(a => Tier(a.SkillId), StringComparer.Ordinal).First();
            yield return new Common.MemoryAbility { Id = pick.Id, Level = pick.Level };
        }
        if (mode == Mode.Hif)
        {
            var festival = master.All<Master.MemoryAbility>()
                .Where(a => a.IsUniqueActivation && a.Level == 1 && a.ProduceGroupIds.Contains(group) && a.SkillId.Contains("for_hif_memory", StringComparison.Ordinal))
                .GroupBy(a => a.Id)
                .Select(g => g.First())
                .ToList();
            if (festival.Count > 0)
            {
                var pick = festival[random.Next(festival.Count)];
                yield return new Common.MemoryAbility { Id = pick.Id, Level = pick.Level };
            }
        }
    }

    private static double Piecewise(double value, (double Threshold, double Base, double Multiplier)[] regimes)
    {
        double previous = 0;
        foreach (var (threshold, floor, multiplier) in regimes)
        {
            if (value <= threshold)
            {
                return floor + (value - previous) * multiplier;
            }
            previous = threshold;
        }
        return 0;
    }

    private static int Tiered(int score, (int Base, double Multiplier)[] tiers)
    {
        double rating = 0;
        double left = score;
        foreach (var (floor, multiplier) in tiers)
        {
            if (left > floor)
            {
                rating += (left - floor) * multiplier;
                left = floor;
            }
        }
        return (int)Math.Floor(rating);
    }

    private static bool Plan(ProducePlanType plan, Master.IdolCard idol) => plan == idol.PlanType || plan == ProducePlanType.Common;

    private static bool Matches(IEnumerable<string> groups, string style) => groups.Any(g => g.Contains(style, StringComparison.Ordinal));

    private static string Style(Master.IdolCard idol) => Snake(idol.ExamEffectType.ToString());

    private static string BaseSkill(string skillId)
    {
        var parts = skillId.Split('-');
        return parts.Length > 2 ? string.Join('-', parts[..^2]) : skillId;
    }

    private static string Tier(string skillId)
    {
        var parts = skillId.Split('-');
        return parts.Length > 2 ? parts[^2] : "";
    }

    private static string Snake(string pascal)
    {
        return string.Concat(pascal.Select((c, i) => char.IsUpper(c) && i > 0 ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
    }
}
