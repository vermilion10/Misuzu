using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;
using Season = Campus.Common.Proto.Client.Api.RefineTopResponse.Types.Refine;

namespace Misuzu.Server.Refine;

public static class RefineStarter
{
    public const int HalfSectionNumber = 5;
    private const int BasePermil = 1000;
    private const int MaxVariantUpgrade = 3;

    public static void UpdateMemoryDeck(UserTransaction tx, MasterStore master, RefineUpdateMemoryDeckRequest request)
    {
        var setting = master.All<Master.Setting>().First();
        if (request.PlanType is not (ProducePlanType.Plan1 or ProducePlanType.Plan2 or ProducePlanType.Plan3)
            || request.Number < 1 || request.Number > setting.RefineMaxMemoryDeckCount
            || request.Name.Length > setting.RefineMemoryDeckNameLengthLimit
            || request.SubUserMemoryIds.Count > setting.RefineMaxSubMemoryCount
            || request.SubUserMemoryIds.Where(id => id.Length > 0).GroupBy(id => id).Any(g => g.Count() > 1))
        {
            throw GameErrorException.Invalid($"refine memory deck {request.PlanType} {request.Number} with {request.SubUserMemoryIds.Count} memories");
        }
        foreach (var id in request.SubUserMemoryIds.Where(id => id.Length > 0))
        {
            _ = tx.Find<UserMemory>(id) ?? throw GameErrorException.NotFound($"memory {id}");
        }
        var row = new UserRefineMemoryDeck { PlanType = request.PlanType, Number = request.Number, Name = request.Name };
        row.SubUserMemoryIds.AddRange(request.SubUserMemoryIds);
        row.VariantProduceCards.AddRange(request.VariantProduceCards);
        tx.Put(row);
    }

    public static string Start(UserTransaction tx, MasterStore master, RefineSeasons seasons, Random random, RefineStartRequest request)
    {
        if (RefineRun.IsActive(tx.Single<UserRefineProgress>()))
        {
            throw GameErrorException.Invalid("a refine run is already open");
        }
        var season = seasons.Get(request.RefineId, tx.Now);
        var idolCard = master.Find<Master.IdolCard>(request.IdolCardId) ?? throw GameErrorException.NotFound($"idol card {request.IdolCardId}");
        var owned = tx.Find<UserIdolCard>(idolCard.Id) ?? throw GameErrorException.Invalid($"idol card {idolCard.Id} is not owned");
        if (idolCard.PlanType != season.PlanType)
        {
            throw GameErrorException.Invalid($"idol card {idolCard.Id} does not fit {season.RefineId}");
        }
        var memory = request.MainUserMemoryId.Length > 0
            ? tx.Find<UserMemory>(request.MainUserMemoryId) ?? throw GameErrorException.NotFound($"memory {request.MainUserMemoryId}")
            : DefaultMemory(master, season, idolCard, owned);
        if (memory.IdolCardId != idolCard.Id)
        {
            throw GameErrorException.Invalid($"memory {memory.UserMemoryId} belongs to {memory.IdolCardId}");
        }
        var deck = tx.Find<UserRefineMemoryDeck>(request.MemoryDeckPlanType, request.MemoryDeckNumber);
        if (deck is null && (request.MemoryDeckNumber < 0 || request.MemoryDeckNumber > master.All<Master.Setting>().First().RefineMaxMemoryDeckCount))
        {
            throw GameErrorException.NotFound($"refine memory deck {request.MemoryDeckPlanType} {request.MemoryDeckNumber}");
        }
        var subs = (deck?.SubUserMemoryIds ?? []).Select(id => tx.Find<UserMemory>(id)).OfType<UserMemory>().ToList();
        var conversions = tx.All<UserProduceCardConversion>().Where(c => c.Enable).ToList();
        var before = conversions.Select(c => c.BeforeProduceCardId).ToHashSet(StringComparer.Ordinal);

        bool Dropped(string cardId) => season.ExcludeProduceCardIds.Contains(cardId) || before.Contains(cardId)
            || master.Find<Master.ProduceCard>(cardId, 0) is not { } card || card.OriginIdolCardId.Length > 0 && card.OriginIdolCardId != idolCard.Id;

        var progress = new UserRefineProgress
        {
            RefineStartTime = season.StartTime,
            RefineEndTime = season.EndTime,
            RefineId = season.RefineId,
            RefineName = season.Name,
            RefineSettingId = season.RefineSettingId,
            RefineProduceCardCustomizeGroupId = $"refine_produce_card_customize_group-{RefineSeasons.ContentKey(season)}",
            HalfSectionNumber = HalfSectionNumber,
            CharacterId = memory.CharacterId,
            IdolCardId = memory.IdolCardId,
            IdolCardSkinId = memory.IdolCardSkinId,
            IdolCardLevelLimitRank = memory.IdolCardLevelLimitRank,
            IdolCardPotentialRank = memory.IdolCardPotentialRank,
            IsPrimaStella = memory.IsPrimaStella,
            ProducerLevel = Progression.Level(master, tx.Single<UserProfile>().Exp),
            StatusType = RefineProgressStatusType.OpeningAdv,
            VocalPermil = BasePermil + memory.Vocal,
            DancePermil = BasePermil + memory.Dance,
            VisualPermil = BasePermil + memory.Visual,
            Stamina = memory.Stamina,
            MaxStamina = memory.Stamina,
        };
        progress.RefineExcludeProduceCardIds.AddRange(season.ExcludeProduceCardIds);
        progress.ProduceCardSkins.AddRange(Cards.CardSkins.For(tx, memory.CharacterId).Select(s => new UserRefineProgress.Types.ProduceCardSkin { ProduceCardId = s.CardId, ProduceCardSkinId = s.SkinId }));
        progress.ConvertProduceCardIds.AddRange(conversions.Select(c => c.AfterProduceCardId));
        progress.VariantProduceCards.AddRange((deck?.VariantProduceCards ?? []).Where(c => !Dropped(c.Id)));
        progress.ProduceItems.AddRange(memory.ExamBattleProduceItemIds.Select(id => new UserRefineProgress.Types.ProduceItem { ProduceItemId = id }));
        progress.SubMemoryProduceItemIds.AddRange(subs.SelectMany(m => m.ExamBattleProduceItemIds).Distinct(StringComparer.Ordinal)
            .Where(id => !memory.ExamBattleProduceItemIds.Contains(id) && master.Find<Master.ProduceItem>(id) is { OriginIdolCardId.Length: 0 }));

        tx.DeleteAll(UserTables.For<UserRefineProgressPresent>());
        tx.DeleteAll(UserTables.For<UserRefineProgressSetup>());
        tx.DeleteAll(UserTables.For<UserRefineProgressExamMission>());
        tx.DeleteAll(UserTables.For<UserRefineProgressEffect>());
        tx.DeleteAll(UserTables.For<UserRefineProgressSectionStep>());
        tx.DeleteAll(UserTables.For<UserRefineProgressProduceCard>());
        tx.DeleteAll(UserTables.For<UserRefineProgressSubProduceCard>());
        var run = new RefineRun(tx, master, seasons, season, progress, random);
        foreach (var card in memory.ExamBattleProduceCards.Where(c => !Dropped(c.Id)))
        {
            run.AddCard(card);
        }
        var fill = master.Find<Master.ExamContestEmbedProduceCard>(run.Setting.ExamContestEmbedProduceCardID, idolCard.ExamEffectType)?.ProduceCardIds ?? [];
        foreach (var id in fill.Where(id => !Dropped(id)))
        {
            if (run.Cards.Count >= run.Setting.MinInitialProduceCardCount)
            {
                break;
            }
            if (master.Find<Master.ProduceCard>(id, 0)?.NoDeckDuplication != true || run.Cards.All(c => c.ProduceCardId != id))
            {
                run.AddCard(new ProduceCard { Id = id });
            }
        }
        var copies = subs.SelectMany(m => m.ExamBattleProduceCards).GroupBy(c => c.Id).ToDictionary(g => g.Key, g => Math.Min(MaxVariantUpgrade, g.Count()), StringComparer.Ordinal);
        foreach (var card in subs.SelectMany(m => m.ExamBattleProduceCards).Where(c => !Dropped(c.Id)))
        {
            if (master.Find<Master.ProduceCard>(card.Id, 0)?.NoDeckDuplication == true && run.SubCards.Any(c => c.ProduceCardId == card.Id))
            {
                continue;
            }
            run.AddSubCard(progress.VariantProduceCards.FirstOrDefault(c => c.Id == card.Id) ?? new ProduceCard { Id = card.Id, UpgradeCount = copies[card.Id] });
        }
        CreateSteps(tx, season);
        RefineSetups.ResetCounters(run);
        run.Save();
        return RefineRun.NewUuid(tx);
    }

    private static void CreateSteps(UserTransaction tx, Season season)
    {
        foreach (var section in season.Sections.OrderBy(s => s.SectionNumber))
        {
            var lesson = new UserRefineProgressSectionStep { SectionNumber = section.SectionNumber, SectionStepNumber = 1 };
            lesson.SelectableStepTypes.AddRange([RefineStepType.LessonVocal, RefineStepType.LessonDance, RefineStepType.LessonVisual]);
            if (section.SectionNumber == 1)
            {
                RefineLessons.SetThresholds(lesson, []);
            }
            tx.Put(lesson);
            var setup = new UserRefineProgressSectionStep { SectionNumber = section.SectionNumber, SectionStepNumber = 2 };
            setup.SelectableStepTypes.Add(RefineStepType.Setup);
            tx.Put(setup);
            var audition = new UserRefineProgressSectionStep { SectionNumber = section.SectionNumber, SectionStepNumber = 3, RefineStepAuditionId = section.RefineStepAuditionId };
            audition.SelectableStepTypes.Add(RefineStepType.Audition);
            tx.Put(audition);
        }
    }

    private static UserMemory DefaultMemory(MasterStore master, Season season, Master.IdolCard idolCard, UserIdolCard owned)
    {
        var source = master.Find<Master.RefineDefaultMemory>(season.PlanType) ?? throw GameErrorException.NotFound($"refine default memory {season.PlanType}");
        var memory = new UserMemory
        {
            CharacterId = idolCard.CharacterId,
            IdolCardId = idolCard.Id,
            IdolCardSkinId = owned.IdolCardSkinId.Length > 0 ? owned.IdolCardSkinId : idolCard.OriginalIdolCardSkinId,
            IdolCardLevelLimitRank = owned.LevelLimitRank,
            IdolCardPotentialRank = owned.PotentialRank,
            IsPrimaStella = owned.PrimaStellaUpgradedTime > 0,
            Vocal = source.Vocal,
            Dance = source.Dance,
            Visual = source.Visual,
            Stamina = source.Stamina,
        };
        if (idolCard.ProduceCardId.Length > 0)
        {
            memory.ExamBattleProduceCards.Add(new ProduceCard { Id = idolCard.ProduceCardId });
        }
        memory.ExamBattleProduceCards.AddRange(source.ProduceCardIds.Select(id => new ProduceCard { Id = id }));
        memory.ExamBattleProduceItemIds.AddRange(new[] { idolCard.BeforeProduceItemId }.Concat(source.ProduceItemIds).Where(id => id.Length > 0));
        return memory;
    }
}
