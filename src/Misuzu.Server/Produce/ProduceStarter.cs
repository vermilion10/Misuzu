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

    public static ProduceStartResponse Start(UserTransaction tx, MasterStore master, ReplayStore replay, Daily.ScoreRush scoreRush, ProduceStartRequest request, Random random, ILogger logger)
    {
        var produce = master.Find<Master.Produce>(request.ProduceId) ?? throw GameErrorException.Invalid($"produce {request.ProduceId}");
        var group = master.Find<Master.ProduceGroup>(request.ProduceGroupId) ?? throw GameErrorException.Invalid($"produce group {request.ProduceGroupId}");
        if (!group.ProduceIds.Contains(produce.Id))
        {
            throw GameErrorException.Invalid($"{produce.Id} is not in {group.Id}");
        }
        var layout = ProduceLayouts.For(produce.Id) ?? throw GameErrorException.Invalid($"{produce.Id} is not supported by this server yet");
        var selection = produce.ProduceSplitType == ProduceSplitType.Final
            ? SelectionMemories.Get(tx, replay, request.UserSelectionMemoryId)
            : null;
        if (selection is not null && selection.ProduceId != produce.SplitPairProduceId)
        {
            throw GameErrorException.Invalid($"selection memory {selection.UserSelectionMemoryId} is from {selection.ProduceId}");
        }
        var idolCardId = selection?.IdolCardId ?? request.IdolCardId;
        var ownedCard = tx.All<UserIdolCard>().FirstOrDefault(c => c.IdolCardId == idolCardId) ?? throw GameErrorException.NotFound($"idol card {idolCardId}");
        var idolCard = master.Get<Master.IdolCard>(idolCardId);
        var character = master.Get<Master.Character>(idolCard.CharacterId);
        var userCharacter = tx.Find<UserCharacter>(idolCard.CharacterId) ?? new UserCharacter { CharacterId = idolCard.CharacterId };
        var profile = tx.Single<UserProfile>();

        foreach (var table in UserTables.All.Where(t => t.IsList && (t.RowType.Name.StartsWith("UserProduceProgress", StringComparison.Ordinal) || t.RowType.Name == "UserProduceRerollMemory")))
        {
            tx.DeleteAll(table);
        }

        ExamReplays.Clear(tx);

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
            StartDearnessLevel = Progression.BondLevel(tx, idolCard.CharacterId),
            Status = ProduceProgressStatus.OpeningAdv,
            ProduceNavigationNormalNumber = 1,
            ProduceNavigationAuditionNumber = NavigationNumber(master, produce.ProduceNavigationAuditionId, random),
            ResultMemory = new Common.Memory(),
            LessonGrowthResult = new Common.ProduceLessonGrowthResult(),
            ExamEndResult = new Common.ProduceExamEndResult(),
            ProduceCardRemainSelectRerollCount = 1,
            HiddenProduceCardExclude = true,
            HiddenShopReroll = true,
            IsPrimaStella = ownedCard.PrimaStellaUpgradedTime > 0,
            IsChangeCostumeProduce = request.IsChangeCostumeProduce,
            IsChangeCostumeLive = request.IsChangeCostumeLive,
            IsChangeCostumeTraining = request.IsChangeCostumeTraining,
        };
        if (selection is not null)
        {
            progress.UserSelectionMemoryId = selection.UserSelectionMemoryId;
            progress.IdolCardSkinId = selection.IdolCardSkinId.Length > 0 ? selection.IdolCardSkinId : progress.IdolCardSkinId;
            progress.StartDearnessLevel = selection.StartDearnessLevel;
        }
        progress.ChangeCostumeLiveUnitCharacterIds.AddRange(request.ChangeCostumeLiveUnitCharacterIds);
        progress.ChangeCostumeTrainingUnitCharacterIds.AddRange(request.ChangeCostumeTrainingUnitCharacterIds);
        progress.LiveAdditionalAssetNumbers.AddRange(request.LiveAdditionalAssetNumbers);
        progress.ProduceCardSkins.AddRange(Cards.CardSkins.For(tx, idolCard.CharacterId).Select(s => new UserProduceProgress.Types.ProduceCardSkin { ProduceCardId = s.CardId, ProduceCardSkinId = s.SkinId }));
        ProduceLives.Prepare(tx, master, progress);
        progress.ProduceBoostItemIds.AddRange(request.ProduceBoostItemIds);
        progress.TrueEndProduceTypes.AddRange(userCharacter.TrueEndProduceTypes);
        foreach (var clearGroup in master.All<Master.ProduceGroup>())
        {
            var firstClear = $"cd_produce_{clearGroup.Id}_first-clear-{idolCard.CharacterId}";
            if (master.All<Master.ConditionSet>().Any(c => c.Id == firstClear)
                && tx.All<UserProduceCharacter>().Any(c => c.CharacterId == idolCard.CharacterId && clearGroup.ProduceIds.Contains(c.ProduceId) && c.ClearCount > 0))
            {
                progress.SatisfiedConditionSetIds.Add(firstClear);
            }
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
        var easyItems = EasyMode.Items(tx, master, group, produce, idolCard.CharacterId, progress.StartDearnessLevel);
        progress.ProduceItems.AddRange(easyItems.Select(id => new UserProduceProgress.Types.ProduceItem { ProduceItemId = id }));
        RushRun.Clear(tx);
        if (request.IsHighScoreRush)
        {
            RushRun.Begin(tx, master, progress, scoreRush.EventId, scoreRush.Open(tx, idolCard.CharacterId, group.Id));
        }
        AddCharacterSkills(master, progress, idolCard.CharacterId);
        AddIdolCardSkills(master, progress, idolCard, ownedCard);
        if (progress.IsPrimaStella && produce.ProduceSplitType == ProduceSplitType.Final)
        {
            progress.IdolCardProduceSkills.AddRange(master.All<Master.IdolCardPrimaStellaProduceSkill>().Where(s => s.Id == idolCard.IdolCardPrimaStellaProduceSkillId).OrderBy(s => s.Order)
                .Select(s => new UserProduceProgress.Types.ProduceSkill { Id = s.ProduceSkillId, Level = s.ProduceSkillLevel }));
        }

        tx.DeleteLocal("ProduceShopDiscount", "p_card_search-deck_all");
        var run = new ProduceRun(tx, master, random, progress);
        long rentalMoney = 0;
        if (selection is null)
        {
            run.SetDeck(BuildDeck(master, produce, idolCard, ownedCard));
            run.SetSupportCards(BuildSupportCards(tx, master, replay, request));
            run.SetMemories(BuildMemories(tx, master, request, out rentalMoney));
        }
        else
        {
            run.SetDeck(SelectionDeck(master, selection));
            run.SetSupportCards(SelectionSupportCards(master, selection));
            run.SetMemories(SelectionSlots(selection));
        }

        var upgradeEventCards = EasyMode.UpgradeSupportEventCards(tx, master);
        foreach (var support in run.SupportCards)
        {
            support.EventProduceCardUpgrade = upgradeEventCards;
        }
        progress.MaxStamina = progress.Stamina;
        SkillEngine.Fire(run, new TriggerContext(ProducePhaseType.ProduceStart), logger);
        var firedEasyItems = progress.ProduceItems.Where(i => easyItems.Contains(i.ProduceItemId)).ToList();
        if (selection is not null)
        {
            RestoreSelection(run, selection);
            foreach (var item in progress.ProduceItems.Where(i => EasyMode.IsEasy(master, i.ProduceItemId)).ToList())
            {
                progress.ProduceItems.Remove(item);
            }
            progress.ProduceItems.AddRange(firedEasyItems);
            RushRun.RestoreItems(run);
            GrowthPanels.ApplyLevelChanges(run, selection);
        }
        GrowthPanels.Apply(run, produce, group, logger);
        progress.MaxStamina = progress.Stamina;
        if (selection is not null)
        {
            foreach (var row in SelectionMemories.Events(tx, selection))
            {
                tx.Put(row.Clone());
            }
            SelectionMemories.MarkUsed(tx, selection);
        }

        foreach (var (week, index) in layout.Select((w, i) => (w, i)))
        {
            tx.Put(BuildSchedule(run, produce, week, index + 1));
        }
        foreach (var card in run.Deck) tx.Put(card);
        run.SaveSupportCards();
        run.SaveMemories();
        tx.Put(new UserProduceProgressAudition { StepSelectNumber = 1 });
        run.SaveProgress();

        Daily.ActionPoints.Spend(tx, master, produce.ActionPointQuantity);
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
        tx.PutLocal("ProduceSession", new Google.Protobuf.WellKnownTypes.StringValue { Value = request.ClientProduceUuid }, "client");
        return response;
    }

    private static IEnumerable<UserProduceProgressProduceCard> SelectionDeck(MasterStore master, Common.SelectionMemory selection)
    {
        var number = 1;
        foreach (var card in selection.ProduceCards)
        {
            var row = new UserProduceProgressProduceCard
            {
                Number = number++,
                ProduceCardId = card.ProduceCard.Id,
                UpgradeCount = card.ProduceCard.UpgradeCount,
                ProduceCardSkinId = card.ProduceCard.ProduceCardSkinId,
                OriginType = card.FromMemory ? ProduceResourceOriginType.MemoryAbility : master.Find<Master.ProduceCard>(card.ProduceCard.Id, card.ProduceCard.UpgradeCount)?.OriginIdolCardId == selection.IdolCardId ? ProduceResourceOriginType.IdolCard : ProduceResourceOriginType.Produce,
            };
            row.Customizes.AddRange(card.ProduceCard.Customizes);
            yield return row;
        }
    }

    private static IEnumerable<UserProduceProgressSupportCard> SelectionSupportCards(MasterStore master, Common.SelectionMemory selection)
    {
        foreach (var saved in selection.SupportCards.OrderBy(s => s.Number))
        {
            var card = master.Get<Master.SupportCard>(saved.SupportCardId);
            var row = new UserProduceProgressSupportCard
            {
                Number = saved.Number,
                IsRental = saved.IsRental,
                SupportCardId = card.Id,
                Level = saved.Level,
                LevelLimitRank = saved.LevelLimitRank,
                ProduceCardUpgradePermil = card.ProduceCardUpgradePermil,
            };
            var skills = saved.ProduceSkills.Count > 0 ? saved.ProduceSkills.Select(s => (s.Id, s.Level)) : SupportCardSkills(master, card, saved.Level);
            foreach (var (skillId, skillLevel) in skills)
            {
                row.ProduceSkillIds.Add(skillId);
                row.ProduceSkillLevels.Add(skillLevel);
                row.ProduceSkillTriggerCounts.Add(0);
                row.ProduceSkills.Add(new UserProduceProgressSupportCard.Types.ProduceSkill { Id = skillId, Level = skillLevel });
            }
            yield return row;
        }
    }

    private static IEnumerable<UserProduceProgressMemory> SelectionSlots(Common.SelectionMemory selection)
    {
        foreach (var slot in selection.Memories.OrderBy(m => m.Number))
        {
            var row = new UserProduceProgressMemory { Number = slot.Number, UserMemoryId = slot.UserMemoryId, IsRental = slot.IsRental, Memory = slot.Memory ?? new Common.Memory() };
            var abilities = slot.MemoryAbilities.Count > 0
                ? slot.MemoryAbilities.Select(a => new UserProduceProgressMemory.Types.MemoryAbility { Id = a.Id, Level = a.Level, TriggerCount = a.TriggerCount })
                : row.Memory.Abilities.Select(a => new UserProduceProgressMemory.Types.MemoryAbility { Id = a.Id, Level = a.Level });
            row.Abilities.AddRange(abilities);
            yield return row;
        }
    }

    private static bool IsLegend(ProduceRun run, UserProduceProgressProduceCard card)
    {
        return run.Master.Find<Master.ProduceCard>(card.ProduceCardId, card.UpgradeCount) is { } master && master.OriginPrimaStellaIdolCardId == run.Progress.IdolCardId;
    }

    private static void RestoreSelection(ProduceRun run, Common.SelectionMemory selection)
    {
        var p = run.Progress;
        run.EffectResults.Clear();
        foreach (var extra in run.Deck.Where(c => c.Number > selection.ProduceCards.Count && !IsLegend(run, c)).ToList())
        {
            run.Transaction.Delete(extra);
            run.Deck.Remove(extra);
        }
        foreach (var card in run.Deck)
        {
            card.Deleted = false;
        }
        p.Vocal = selection.Vocal;
        p.Dance = selection.Dance;
        p.Visual = selection.Visual;
        p.VocalGrowthRatePermil = selection.VocalGrowthRatePermil;
        p.DanceGrowthRatePermil = selection.DanceGrowthRatePermil;
        p.VisualGrowthRatePermil = selection.VisualGrowthRatePermil;
        p.Stamina = selection.Stamina;
        p.Star = selection.Star;
        p.ProducePoint = 0;
        p.EventBusinessVoteCountPermil = 0;
        p.LessonVocalSpChangeRatePermil = selection.LessonVocalSpChangeRatePermil;
        p.LessonDanceSpChangeRatePermil = selection.LessonDanceSpChangeRatePermil;
        p.LessonVisualSpChangeRatePermil = selection.LessonVisualSpChangeRatePermil;
        p.StaminaRecoverValueRatePermil = selection.StaminaRecoverValueRatePermil;
        p.StaminaReduceValueRatePermil = selection.StaminaReduceValueRatePermil;
        p.ProducePointAdditionValueRatePermil = selection.ProducePointAdditionValueRatePermil;
        p.ProduceCardRemainSelectRerollCount = selection.ProduceCardRemainSelectRerollCount;
        p.ProduceCardRemainExcludeCount = selection.ProduceCardRemainExcludeCount;
        p.ShopRemainRerollCount = selection.ShopRemainRerollCount;
        p.HiddenProduceCardReroll = selection.HiddenProduceCardReroll;
        p.HiddenProduceCardExclude = selection.HiddenProduceCardExclude;
        p.HiddenShopReroll = selection.HiddenShopReroll;
        p.VocalAdditionalLimit = selection.VocalAdditionalLimit;
        p.DanceAdditionalLimit = selection.DanceAdditionalLimit;
        p.VisualAdditionalLimit = selection.VisualAdditionalLimit;
        p.ExcludeProduceCardIds.Clear();
        p.ExcludeProduceCardIds.AddRange(selection.ExcludeProduceCardIds);
        p.ProduceItems.Clear();
        p.ProduceItems.AddRange(selection.ProduceItems.Select(i => new UserProduceProgress.Types.ProduceItem { ProduceItemId = i.Id, FireCount = i.TriggerCount, ReactionCount = i.ReactionCount }));
        foreach (var support in run.SupportCards)
        {
            var saved = selection.SupportCards.FirstOrDefault(s => s.Number == support.Number);
            if (saved is null)
            {
                continue;
            }
            foreach (var skill in support.ProduceSkills)
            {
                skill.TriggerCount = saved.ProduceSkills.FirstOrDefault(s => s.Id == skill.Id)?.TriggerCount ?? 0;
            }
            for (var i = 0; i < support.ProduceSkillTriggerCounts.Count && i < support.ProduceSkills.Count; i++)
            {
                support.ProduceSkillTriggerCounts[i] = support.ProduceSkills[i].TriggerCount;
            }
        }
        SupportUpgrades.Apply(run);
        foreach (var slot in run.Memories)
        {
            var saved = selection.Memories.FirstOrDefault(m => m.Number == slot.Number);
            foreach (var ability in slot.Abilities)
            {
                ability.TriggerCount = saved?.MemoryAbilities.FirstOrDefault(a => a.Id == ability.Id)?.TriggerCount ?? ability.TriggerCount;
            }
        }
        foreach (var item in selection.ProduceCustomizeItems.Select((c, i) => (c, i)))
        {
            run.Transaction.Put(new UserProduceProgressProduceCustomizeItem { Number = item.i + 1, ProduceCustomizeItemId = item.c.ProduceCustomizeItemId, TriggerCount = item.c.TriggerCount, ReactionCount = item.c.ReactionCount });
        }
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
        var number = 1;
        foreach (var slot in request.SupportCards)
        {
            int level;
            SupportCardLevelLimitRank rank;
            var rental = slot.RentalPublicUserId.Length > 0;
            if (rental)
            {
                (level, rank) = Rentals.SupportCard(master, replay, slot.SupportCardId, slot.RentalPublicUserId)
                    ?? throw GameErrorException.NotFound($"rental support card {slot.SupportCardId}");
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

    private static List<UserProduceProgressMemory> BuildMemories(UserTransaction tx, MasterStore master, ProduceStartRequest request, out long rentalMoney)
    {
        rentalMoney = 0;
        var rows = new List<UserProduceProgressMemory>();
        var number = 1;
        foreach (var slot in request.Memories)
        {
            Common.Memory memory;
            var rental = slot.RentalPublicUserId.Length > 0;
            if (rental)
            {
                memory = Rentals.Memory(tx, master, slot.UserMemoryId) ?? throw GameErrorException.NotFound($"rental memory {slot.UserMemoryId}");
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
        if (week.IsOpenLesson)
        {
            OpenLessons.Schedule(run, row, week.OpenLesson, week.OpenLessonStar, LessonSpBasePermil);
        }
        else if (week.IsLegendLesson)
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
        if (row.StepSubParameterTypes.Count == 0)
        {
            row.StepSubParameterTypes.AddRange(row.StepTypes.Select(_ => ProduceParameterType.Unknown));
        }
        return row;
    }

    public static int NavigationNumber(MasterStore master, string navigationId, Random random)
    {
        var numbers = master.All<Master.ProduceNavigation>().Where(n => n.Id == navigationId).Select(n => n.Number).ToList();
        return numbers.Count == 0 ? 1 : numbers[random.Next(numbers.Count)];
    }

    public static int ProducerLevel(MasterStore master, long exp)
    {
        return master.All<Master.ProducerLevel>().Where(l => l.TotalExp <= exp).Select(l => l.Level).DefaultIfEmpty(1).Max();
    }
}
