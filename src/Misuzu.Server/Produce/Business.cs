using Campus.Common.Proto.Client.Common;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static class Business
{
    private const int OfferCount = 3;
    private const int MaxBusinessNumber = 24;
    private const int StaminaCost = 5;

    private static readonly (ProduceStepBusinessType Type, string Token)[] Types =
    [
        (ProduceStepBusinessType.ProduceCard, "produce_card"),
        (ProduceStepBusinessType.ProduceDrink, "produce_drink"),
        (ProduceStepBusinessType.ProducePoint, "produce_point"),
        (ProduceStepBusinessType.Stamina, "stamina"),
    ];

    public static void Offer(ProduceRun run)
    {
        run.Transaction.DeleteAll(UserTables.For<UserProduceProgressBusiness>());
        var period = Period(run);
        var produce = run.Progress.ProduceId.Replace('-', '_');
        var plan = PlanToken(run);
        var before = period switch { 1 => "before_1st", 2 => "before_2nd", _ => "before_3rd" };
        var details = run.Master.All<Master.ProduceStepEventDetail>();
        var numbers = Enumerable.Range(1, MaxBusinessNumber).OrderBy(_ => run.Random.Next()).Take(OfferCount).ToList();
        var offers = new List<UserProduceProgressBusiness>();
        foreach (var (type, token) in Types.OrderBy(_ => run.Random.Next()).Take(OfferCount))
        {
            var destination = period * 2 - 1 + run.Random.Next(2);
            var prefix = $"event-detail-business-{produce}-{plan}-{token}-{before}-{destination:00}-";
            var pool = details.Where(d => d.Id.StartsWith(prefix, StringComparison.Ordinal) && !d.Id.EndsWith("-ex", StringComparison.Ordinal)).Select(d => d.Id).ToList();
            if (pool.Count == 0)
            {
                continue;
            }
            var detailId = pool[run.Random.Next(pool.Count)];
            var excellent = details.Any(d => d.Id == detailId + "-ex") ? detailId + "-ex" : detailId;
            var row = new UserProduceProgressBusiness
            {
                BusinessType = type,
                Number = numbers[offers.Count],
                Name = Name(run, detailId),
                DestinationNumber = destination,
                ProduceStepEventDetailId = detailId,
                ExcellentProduceStepEventDetailId = excellent,
            };
            if (type is ProduceStepBusinessType.ProduceCard or ProduceStepBusinessType.ProducePoint)
            {
                row.Stamina = StaminaCost;
            }
            offers.Add(row);
        }
        foreach (var row in offers.OrderBy(r => r.DestinationNumber).ThenBy(r => r.Number))
        {
            run.Transaction.Put(row);
        }
        var featured = offers.Count == 0 ? ProduceStepBusinessType.ProduceDrink : offers[run.Random.Next(offers.Count)].BusinessType;
        run.Progress.StepId = $"event-business-{produce}-{period}-{plan}-{featured.ToString()}";
    }

    public static void Start(ProduceRun run)
    {
        var p = run.Progress;
        var permil = Math.Clamp(292 + (p.Vocal + p.Dance + p.Visual) * 4 / 5, 0, 1000);
        foreach (var row in run.Transaction.All<UserProduceProgressBusiness>())
        {
            row.ExcellentPermil = permil;
            run.Transaction.Put(row);
        }
        p.InProgressStep = true;
    }

    public static ProduceConsumptionResult Select(ProduceRun run, ProduceStepBusinessType type)
    {
        var row = run.Transaction.All<UserProduceProgressBusiness>().FirstOrDefault(b => b.BusinessType == type)
            ?? throw GameErrorException.Invalid($"business {type} is not offered");
        var before = run.Progress.Stamina;
        if (row.Stamina > before)
        {
            throw GameErrorException.Invalid($"stamina {before} is below {row.Stamina}");
        }
        run.ChangeStamina(-row.Stamina);
        var excellent = run.Chance(row.ExcellentPermil);
        run.Progress.OriginStepType = ProduceStepType.Business;
        EventEngine.Begin(run, excellent ? row.ExcellentProduceStepEventDetailId : row.ProduceStepEventDetailId, ProduceProgressStatus.StepAction, ProduceStepType.EventBusiness);
        return new ProduceConsumptionResult { ResourceType = ProduceResourceType.Stamina, Quantity = row.Stamina, BeforeQuantity = before, AfterQuantity = run.Progress.Stamina };
    }

    public static int Period(ProduceRun run)
    {
        var layout = ProduceLayouts.For(run.Progress.ProduceId);
        if (layout is null)
        {
            return 1;
        }
        var auditions = layout.Take(Math.Max(0, run.Progress.StepNumber - 1)).Count(w => w.AuditionChoices > 0);
        return Math.Clamp(auditions + 1, 1, 3);
    }

    public static string PlanToken(ProduceRun run)
    {
        return RewardPools.PlanType(run) switch
        {
            ProducePlanType.Plan1 => "plan1",
            ProducePlanType.Plan2 => "plan2",
            ProducePlanType.Plan3 => "plan3",
            _ => "plan1",
        };
    }

    private static string Name(ProduceRun run, string detailId)
    {
        var storyId = run.Master.Find<Master.ProduceStepEventDetail>(detailId)?.ProduceStoryId ?? "";
        return run.Master.All<Master.ProduceStory>().FirstOrDefault(s => s.Id == storyId)?.Title ?? "";
    }
}
