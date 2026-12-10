using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.Handlers;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class ProduceStarter
{
    private const int LessonSpBasePermil = 150;
    private const string MoneyItemId = "item-money";

    public static ProduceStartResponse Start(UserTransaction tx, MasterStore master, ReplayStore replay, ProduceStartRequest request, Random random, ILogger logger)
    {
        var produce = master.Find<Master.Produce>(request.ProduceId) ?? throw GameErrorException.Invalid($"produce {request.ProduceId}");
        var group = master.Find<Master.ProduceGroup>(request.ProduceGroupId) ?? throw GameErrorException.Invalid($"produce group {request.ProduceGroupId}");
        if (!group.ProduceIds.Contains(produce.Id))
        {
            throw GameErrorException.Invalid($"{produce.Id} is not in {group.Id}");
        }
        var layout = ProduceLayouts.For(produce.Id) ?? throw GameErrorException.Invalid($"{produce.Id} is not supported by this server yet");
        var ownedCard = tx.All<UserIdolCard>().FirstOrDefault(c => c.IdolCardId == request.IdolCardId) ?? throw GameErrorException.NotFound($"idol card {request.IdolCardId}");
        var idolCard = master.Get<Master.IdolCard>(request.IdolCardId);
        var character = master.Get<Master.Character>(idolCard.CharacterId);
        var userCharacter = tx.Find<UserCharacter>(idolCard.CharacterId) ?? new UserCharacter { CharacterId = idolCard.CharacterId };
        var profile = tx.Single<UserProfile>();

        foreach (var table in UserTables.All.Where(t => t.IsList && (t.RowType.Name.StartsWith("UserProduceProgress", StringComparison.Ordinal) || t.RowType.Name == "UserProduceRerollMemory")))
        {
            tx.DeleteAll(table);
        }

        var progress = new UserProduceProgress
        {
            ProduceGroupId = group.Id,
            ProduceId = produce.Id,
            ProducerLevel = ProducerLevel(master, profile.Exp),
            CharacterId = idolCard.CharacterId,
            IdolCardId = idolCard.Id,
            IdolCardSkinId = ownedCard.IdolCardSkinId.Length > 0 ? ownedCard.IdolCardSkinId : idolCard.OriginalIdolCardSkinId,
            IdolCardLevelLimitRank = ownedCard.LevelLimitRank,
            IdolCardPotentialRank = ownedCard.PotentialRank,
            StartDearnessLevel = DearnessLevel(tx, idolCard.CharacterId),
            Status = ProduceProgressStatus.OpeningAdv,
            ProduceNavigationNormalNumber = 1,
            ProduceNavigationAuditionNumber = NavigationNumber(master, produce.ProduceNavigationAuditionId, random),
            ResultMemory = new Common.Memory(),
            LessonGrowthResult = new Common.ProduceLessonGrowthResult(),
            ExamEndResult = new Common.ProduceExamEndResult(),
            ProduceCardRemainSelectRerollCount = 1,
            HiddenProduceCardExclude = true,
            HiddenShopReroll = true,
            IsChangeCostumeProduce = request.IsChangeCostumeProduce,
            IsChangeCostumeLive = request.IsChangeCostumeLive,
            IsChangeCostumeTraining = request.IsChangeCostumeTraining,
        };
        progress.ProduceBoostItemIds.AddRange(request.ProduceBoostItemIds);
        progress.TrueEndProduceTypes.AddRange(userCharacter.TrueEndProduceTypes);
        var firstClear = $"cd_produce_{group.Id}_first-clear-{idolCard.CharacterId}";
        if (master.All<Master.ConditionSet>().Any(c => c.Id == firstClear)
            && tx.All<UserProduceCharacter>().Any(c => c.CharacterId == idolCard.CharacterId && group.ProduceIds.Contains(c.ProduceId) && c.ClearCount > 0))
        {
            progress.SatisfiedConditionSetIds.Add(firstClear);
        }
        progress.ConvertProduceCardIds.AddRange(tx.All<UserProduceCardConversion>().Where(c => c.Enable).Select(c => c.AfterProduceCardId));

        ApplyBaseParameters(master, progress, idolCard, character, ownedCard, userCharacter);
        progress.ProduceItems.Add(new UserProduceProgress.Types.ProduceItem
        {
            ProduceItemId = (int)ownedCard.PotentialRank >= (int)IdolCardPotentialRank._2 && idolCard.AfterProduceItemId.Length > 0
                ? idolCard.AfterProduceItemId
                : idolCard.BeforeProduceItemId,
        });
        foreach (var itemId in request.ChallengeProduceItemIds.Distinct())
        {
            if (master.Find<Master.ProduceItem>(itemId) is { IsChallenge: true })
            {
                progress.ProduceItems.Add(new UserProduceProgress.Types.ProduceItem { ProduceItemId = itemId });
            }
        }
        AddCharacterSkills(master, progress, idolCard.CharacterId);
        AddIdolCardSkills(master, progress, idolCard, ownedCard);

        var run = new ProduceRun(tx, master, random, progress);
        run.SetDeck(BuildDeck(master, produce, idolCard, ownedCard));
        run.SetSupportCards(BuildSupportCards(tx, master, replay, request));
        var memories = BuildMemories(tx, replay, request, out var rentalMoney);
        run.SetMemories(memories);

        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.ProduceStart), logger);
        progress.MaxStamina = progress.Stamina;

        foreach (var (week, index) in layout.Select((w, i) => (w, i)))
        {
            tx.Put(BuildSchedule(run, produce, week, index + 1));
        }
        foreach (var card in run.Deck) tx.Put(card);
        run.SaveSupportCards();
        run.SaveMemories();
        tx.Put(new UserProduceProgressAudition { StepSelectNumber = 1 });
        run.SaveProgress();

        SpendActionPoints(tx, produce.ActionPointQuantity);
        foreach (var itemId in request.ProduceBoostItemIds)
        {
            Inventory.Consume(tx, itemId, 1);
        }
        if (rentalMoney > 0)
        {
            Inventory.Consume(tx, MoneyItemId, rentalMoney);
        }
        if (request.Memories.Any(m => m.RentalPublicUserId.Length > 0))
        {
            Counters.Increment(tx, CountType.ProduceRentalMemory);
        }

        var response = new ProduceStartResponse
        {
            ProduceUuid = Guid.NewGuid().ToString(),
            DeviceProduceUuid = Guid.NewGuid().ToString(),
        };
        response.EffectResults.AddRange(run.EffectResults);
        tx.PutLocal("ProduceSession", new ProduceStartResponse { ProduceUuid = response.ProduceUuid, DeviceProduceUuid = response.DeviceProduceUuid }, "current");
        return response;
    }

    private static void ApplyBaseParameters(MasterStore master, UserProduceProgress p, Master.IdolCard card, Master.Character character, UserIdolCard owned, UserCharacter userCharacter)
    {
        p.Vocal = card.ProduceVocal;
        p.Dance = card.ProduceDance;
        p.Visual = card.ProduceVisual;
        p.VocalGrowthRatePermil = card.ProduceVocalGrowthRatePermil;
        p.DanceGrowthRatePermil = card.ProduceDanceGrowthRatePermil;
        p.VisualGrowthRatePermil = card.ProduceVisualGrowthRatePermil;
        p.Stamina = card.ProduceStamina;
        foreach (var row in master.All<Master.IdolCardLevelLimitStatusUp>().Where(r => r.Id == card.IdolCardLevelLimitStatusUpId && (int)r.Rank <= (int)owned.LevelLimitRank))
        {
            p.Vocal += row.ProduceVocal;
            p.Dance += row.ProduceDance;
            p.Visual += row.ProduceVisual;
            if (row.EffectTypes.Contains(IdolCardLevelLimitEffectType.ProduceStamina))
            {
                p.Stamina += row.EffectValue;
            }
        }
        foreach (var row in master.All<Master.IdolCardPotential>().Where(r => r.Id == card.IdolCardPotentialId && (int)r.Rank <= (int)owned.PotentialRank))
        {
            p.VocalGrowthRatePermil += row.ProduceVocalGrowthRatePermil;
            p.DanceGrowthRatePermil += row.ProduceDanceGrowthRatePermil;
            p.VisualGrowthRatePermil += row.ProduceVisualGrowthRatePermil;
            if (row.EffectTypes.Contains(IdolCardPotentialEffectType.ProduceStamina))
            {
                p.Stamina += row.EffectValue;
            }
        }
        foreach (var row in master.All<Master.CharacterTrueEndBonus>().Where(r => r.Id == character.CharacterTrueEndBonusId && userCharacter.TrueEndProduceTypes.Contains(r.ProduceType)))
        {
            p.Vocal += row.ProduceVocal;
            p.Dance += row.ProduceDance;
            p.Visual += row.ProduceVisual;
            p.VocalGrowthRatePermil += row.ProduceVocalGrowthRatePermil;
            p.DanceGrowthRatePermil += row.ProduceDanceGrowthRatePermil;
            p.VisualGrowthRatePermil += row.ProduceVisualGrowthRatePermil;
            p.Stamina += row.ProduceStamina;
        }
    }

    private static void AddCharacterSkills(MasterStore master, UserProduceProgress p, string characterId)
    {
        var levels = new Dictionary<string, int>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var row in master.All<Master.CharacterDearnessLevel>().Where(r => r.CharacterId == characterId && r.DearnessLevel <= p.StartDearnessLevel).OrderBy(r => r.DearnessLevel))
        {
            foreach (var skill in row.ProduceSkills)
            {
                if (!levels.ContainsKey(skill.Id))
                {
                    order.Add(skill.Id);
                }
                levels[skill.Id] = Math.Max(levels.GetValueOrDefault(skill.Id), skill.Level);
            }
        }
        p.CharacterProduceSkills.AddRange(order.Select(id => new UserProduceProgress.Types.ProduceSkill { Id = id, Level = levels[id] }));
    }

    private static void AddIdolCardSkills(MasterStore master, UserProduceProgress p, Master.IdolCard card, UserIdolCard owned)
    {
        var skills = master.All<Master.IdolCardLevelLimitProduceSkill>()
            .Where(r => r.Id == card.IdolCardLevelLimitProduceSkillId && (int)r.Rank <= (int)owned.LevelLimitRank)
            .Select(r => (r.ProduceSkillId, r.ProduceSkillLevel, r.Order))
            .Concat(master.All<Master.IdolCardPotentialProduceSkill>()
                .Where(r => r.Id == card.IdolCardPotentialProduceSkillId && (int)r.Rank <= (int)owned.PotentialRank)
                .Select(r => (r.ProduceSkillId, r.ProduceSkillLevel, r.Order + 100)))
            .GroupBy(s => s.ProduceSkillId)
            .Select(g => (Id: g.Key, Level: g.Max(s => s.ProduceSkillLevel), Order: g.Min(s => s.Item3)))
            .OrderBy(s => s.Order);
        p.IdolCardProduceSkills.AddRange(skills.Select(s => new UserProduceProgress.Types.ProduceSkill { Id = s.Id, Level = s.Level }));
    }

    private static IEnumerable<UserProduceProgressProduceCard> BuildDeck(MasterStore master, Master.Produce produce, Master.IdolCard card, UserIdolCard owned)
    {
        var upgraded = master.All<Master.IdolCardLevelLimitStatusUp>()
            .Any(r => r.Id == card.IdolCardLevelLimitStatusUpId && (int)r.Rank <= (int)owned.LevelLimitRank && r.EffectTypes.Contains(IdolCardLevelLimitEffectType.ProduceCardUpgrade));
        yield return new UserProduceProgressProduceCard { Number = 1, ProduceCardId = card.ProduceCardId, UpgradeCount = upgraded ? 1 : 0, OriginType = ProduceResourceOriginType.IdolCard };
        var number = 2;
        if (card.SecondProduceCardId.Length > 0)
        {
            yield return new UserProduceProgressProduceCard { Number = number++, ProduceCardId = card.SecondProduceCardId, UpgradeCount = upgraded ? 1 : 0, OriginType = ProduceResourceOriginType.IdolCard };
        }
        var deckId = master.All<Master.ProduceInitialDeck>().FirstOrDefault(d => d.ProduceId == produce.Id && d.ExamEffectType == card.ExamEffectType)?.ExamInitialDeckId ?? card.ExamInitialDeckId;
        foreach (var id in master.Find<Master.ExamInitialDeck>(deckId)?.ProduceCardIds ?? [])
        {
            yield return new UserProduceProgressProduceCard { Number = number++, ProduceCardId = id, OriginType = ProduceResourceOriginType.Produce };
        }
    }

    private static IEnumerable<UserProduceProgressSupportCard> BuildSupportCards(UserTransaction tx, MasterStore master, ReplayStore replay, ProduceStartRequest request)
    {
        var rentals = replay.All("/client.api.Produce/ListRentalSupportCard").OfType<ProduceListRentalSupportCardResponse>()
            .SelectMany(r => r.SupportCards.Concat(r.SuggestionSupportCards).Concat(r.NpcSupportCards))
            .ToList();
        var number = 1;
        foreach (var slot in request.SupportCards)
        {
            int level;
            SupportCardLevelLimitRank rank;
            var rental = slot.RentalPublicUserId.Length > 0;
            if (rental)
            {
                var found = rentals.FirstOrDefault(r => r.SupportCardId == slot.SupportCardId && r.Profile?.PublicUserId == slot.RentalPublicUserId)
                    ?? rentals.FirstOrDefault(r => r.SupportCardId == slot.SupportCardId)
                    ?? throw GameErrorException.NotFound($"rental support card {slot.SupportCardId}");
                (level, rank) = (found.Level, found.LevelLimitRank);
            }
            else
            {
                var owned = tx.Find<UserSupportCard>(slot.SupportCardId) ?? throw GameErrorException.NotFound($"support card {slot.SupportCardId}");
                (level, rank) = (owned.Level, owned.LevelLimitRank);
            }
            var card = master.Get<Master.SupportCard>(slot.SupportCardId);
            var row = new UserProduceProgressSupportCard
            {
                Number = number++,
                IsRental = rental,
                SupportCardId = card.Id,
                Level = level,
                LevelLimitRank = rank,
                ProduceCardUpgradePermil = card.ProduceCardUpgradePermil,
            };
            foreach (var (skillId, skillLevel) in SupportCardSkills(master, card, level))
            {
                row.ProduceSkillIds.Add(skillId);
                row.ProduceSkillLevels.Add(skillLevel);
                row.ProduceSkillTriggerCounts.Add(0);
                row.ProduceSkills.Add(new UserProduceProgressSupportCard.Types.ProduceSkill { Id = skillId, Level = skillLevel });
            }
            yield return row;
        }
    }

    private static IEnumerable<(string Id, int Level)> SupportCardSkills(MasterStore master, Master.SupportCard card, int level)
    {
        IEnumerable<(string SkillId, int SkillLevel, int CardLevel, int Order)> rows = card.Type switch
        {
            SupportCardType.Vocal => master.All<Master.SupportCardProduceSkillLevelVocal>().Where(r => r.SupportCardId == card.Id).Select(r => (r.ProduceSkillId, r.ProduceSkillLevel, r.SupportCardLevel, r.Order)),
            SupportCardType.Dance => master.All<Master.SupportCardProduceSkillLevelDance>().Where(r => r.SupportCardId == card.Id).Select(r => (r.ProduceSkillId, r.ProduceSkillLevel, r.SupportCardLevel, r.Order)),
            SupportCardType.Visual => master.All<Master.SupportCardProduceSkillLevelVisual>().Where(r => r.SupportCardId == card.Id).Select(r => (r.ProduceSkillId, r.ProduceSkillLevel, r.SupportCardLevel, r.Order)),
            _ => master.All<Master.SupportCardProduceSkillLevelAssist>().Where(r => r.SupportCardId == card.Id).Select(r => (r.ProduceSkillId, r.ProduceSkillLevel, r.SupportCardLevel, r.Order)),
        };
        return rows.Where(r => r.CardLevel <= level)
            .GroupBy(r => r.SkillId)
            .Select(g => (Id: g.Key, Level: g.Max(r => r.SkillLevel), Order: g.Min(r => r.Order)))
            .OrderBy(s => s.Order)
            .Select(s => (s.Id, s.Level));
    }

    private static List<UserProduceProgressMemory> BuildMemories(UserTransaction tx, ReplayStore replay, ProduceStartRequest request, out long rentalMoney)
    {
        rentalMoney = 0;
        var rentals = replay.All("/client.api.Produce/ListRentalMemory").OfType<ProduceListRentalMemoryResponse>().SelectMany(r => r.Memories).ToList();
        var rows = new List<UserProduceProgressMemory>();
        var number = 1;
        foreach (var slot in request.Memories)
        {
            Common.Memory memory;
            var rental = slot.RentalPublicUserId.Length > 0;
            if (rental)
            {
                var found = rentals.FirstOrDefault(r => r.UserMemoryId == slot.UserMemoryId) ?? throw GameErrorException.NotFound($"rental memory {slot.UserMemoryId}");
                memory = found.Memory.Clone();
                rentalMoney += found.Money;
            }
            else
            {
                var owned = tx.Find<UserMemory>(slot.UserMemoryId) ?? throw GameErrorException.NotFound($"memory {slot.UserMemoryId}");
                memory = MessageCopy.ByName(owned, new Common.Memory());
            }
            var row = new UserProduceProgressMemory { Number = number++, UserMemoryId = slot.UserMemoryId, IsRental = rental, Memory = memory };
            row.Abilities.AddRange(memory.Abilities.Select(a => new UserProduceProgressMemory.Types.MemoryAbility { Id = a.Id, Level = a.Level }));
            rows.Add(row);
        }
        return rows;
    }

    private static UserProduceProgressSchedule BuildSchedule(ProduceRun run, Master.Produce produce, LayoutWeek week, int stepNumber)
    {
        var row = new UserProduceProgressSchedule { StepNumber = stepNumber };
        if (week.AuditionChoices > 0)
        {
            row.MaxAuditionStepSelectNumber = week.AuditionChoices;
        }
        if (week.IsLegendLesson)
        {
            LegendLessons.Schedule(run, row, week.LegendLesson, LessonSpBasePermil);
        }
        else if (week.IsLesson)
        {
            var p = run.Progress;
            var vocalSp = run.Chance(LessonSpBasePermil + p.LessonVocalSpChangeRatePermil);
            var danceSp = run.Chance(LessonSpBasePermil + p.LessonDanceSpChangeRatePermil);
            var visualSp = run.Chance(LessonSpBasePermil + p.LessonVisualSpChangeRatePermil);
            row.StepTypes.Add(vocalSp ? ProduceStepType.SelfLessonVocalSp : ProduceStepType.SelfLessonVocalNormal);
            row.StepTypes.Add(danceSp ? ProduceStepType.SelfLessonDanceSp : ProduceStepType.SelfLessonDanceNormal);
            row.StepTypes.Add(visualSp ? ProduceStepType.SelfLessonVisualSp : ProduceStepType.SelfLessonVisualNormal);
            row.StepTypes.Add(ProduceStepType.Refresh);
            var normal = ProduceLayouts.SelfLessonId(produce.Id, week.LessonPeriod, false);
            var sp = ProduceLayouts.SelfLessonId(produce.Id, week.LessonPeriod, true);
            if (vocalSp) row.VocalSpProduceStepSelfLessonId = sp; else row.VocalProduceStepSelfLessonId = normal;
            if (danceSp) row.DanceSpProduceStepSelfLessonId = sp; else row.DanceProduceStepSelfLessonId = normal;
            if (visualSp) row.VisualSpProduceStepSelfLessonId = sp; else row.VisualProduceStepSelfLessonId = normal;
        }
        else
        {
            row.StepTypes.AddRange(week.Steps);
        }
        row.StepSubParameterTypes.AddRange(row.StepTypes.Select(_ => ProduceParameterType.Unknown));
        return row;
    }

    public static int NavigationNumber(MasterStore master, string navigationId, Random random)
    {
        var numbers = master.All<Master.ProduceNavigation>().Where(n => n.Id == navigationId).Select(n => n.Number).ToList();
        return numbers.Count == 0 ? 1 : numbers[random.Next(numbers.Count)];
    }

    private static void SpendActionPoints(UserTransaction tx, int amount)
    {
        var points = tx.Single<UserActionPoint>();
        points.Quantity = Math.Max(0, points.Quantity - amount);
        points.QuantityUpdateTime = tx.Now.ToUnixTimeMilliseconds();
        tx.Put(points);
    }

    public static int ProducerLevel(MasterStore master, long exp)
    {
        return master.All<Master.ProducerLevel>().Where(l => l.TotalExp <= exp).Select(l => l.Level).DefaultIfEmpty(1).Max();
    }

    private static int DearnessLevel(UserTransaction tx, string characterId)
    {
        return tx.All<UserDearnessStory>().Where(s => s.CharacterId == characterId).Select(s => s.DearnessLevel).DefaultIfEmpty(0).Max();
    }
}
