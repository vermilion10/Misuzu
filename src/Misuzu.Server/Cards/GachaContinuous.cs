using Campus.Common.Proto.Client.Api;
using Campus.Common.Proto.Client.Enums;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.State;
using Common = Campus.Common.Proto.Client.Common;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Cards;

public sealed partial class Gacha
{
    private const string ContinuousRunTable = "GashaContinuousRun";
    private const string ContinuousMissTable = "GashaContinuousMiss";
    private const string ContinuousBestTable = "GashaContinuousBest";
    private const int FirstRoundDraws = 10;
    private const int DrawsPerFixedSlot = 10;
    private const int MissesBeforeGuarantee = 30;
    private const int GuaranteedSsrCount = 2;
    private const int ContinuePermil = 760;
    private const int EndScene = 1;

    private static readonly (int Draws, int Weight)[] RoundSizes = [(3, 20), (5, 40), (7, 10), (10, 30)];
    private static readonly (int Scene, int Weight)[] ContinueScenes = [(2, 70), (3, 12), (4, 8), (5, 6), (6, 4)];
    private static readonly string[] SceneCharacters = ["hski", "ttmr", "fktn", "hmsz", "hume", "jsna"];

    public GashaDrawContinuousResponse DrawContinuous(UserTransaction tx, GashaDrawContinuousRequest request)
    {
        var banner = Banner(request.GashaId);
        if (banner is not { Type: GashaType.Continuous })
        {
            throw GameErrorException.NotFound($"continuous gasha {request.GashaId}");
        }
        var button = master.Find<Master.GashaButton>(request.GashaButtonId);
        if (button is null || banner.GashaButtons.All(b => b.Id != button.Id))
        {
            throw GameErrorException.Invalid($"gasha {request.GashaId} button {request.GashaButtonId}");
        }
        if (InProgress(Run(tx, banner.Id)))
        {
            throw GameErrorException.Invalid($"gasha {banner.Id} is still in progress");
        }
        var rates = ContinuousRates(banner.Id);
        var state = Press(tx, banner.Id, button, 1);
        tx.DeleteLocal(ContinuousMissTable, banner.Id);
        var run = new GashaResumeContinuousResponse { ContinuousProgress = new GashaContinuousProgress { NextDrawRewardCount = FirstRoundDraws } };
        DrawRound(tx, banner.Id, run, rates);

        var response = new GashaDrawContinuousResponse { StepType = run.StepType, GashaButton = state };
        response.DrawResults.AddRange(run.DrawResults);
        return response;
    }

    public GashaPickContinuousDrawRewardCountResponse PickContinuous(UserTransaction tx, string gashaId)
    {
        var run = ActiveRun(tx, gashaId);
        if (run.StepType == GashaContinuousStepType.Drew)
        {
            var progress = run.ContinuousProgress;
            var best = Continuous(tx, gashaId);
            if (Continues(run))
            {
                run.StepType = GashaContinuousStepType.Continued;
                progress.ContinuedCount++;
                progress.NextDrawRewardCount = Weighted(RoundSizes);
                progress.AdvAssetId = Scene(Weighted(ContinueScenes));
                progress.IsSharedUpdated = progress.ContinuedCount > best.SharedContinuedCount;
            }
            else
            {
                run.StepType = GashaContinuousStepType.Result;
                progress.AdvAssetId = Scene(EndScene);
                progress.IsSharedUpdated = progress.ContinuedCount > best.SharedContinuedCount;
                if (progress.IsSharedUpdated)
                {
                    var record = new Common.GashaContinuous { SharedContinuedCount = progress.ContinuedCount, SharedDrawRewardCount = progress.ContinuedDrawRewardCount };
                    record.SharedRewards.AddRange(run.ShareRewards);
                    tx.PutLocal(ContinuousBestTable, record, gashaId);
                }
            }
            tx.PutLocal(ContinuousRunTable, run, gashaId);
        }
        var response = new GashaPickContinuousDrawRewardCountResponse { StepType = run.StepType, ContinuousProgress = run.ContinuousProgress };
        response.ShareRewards.AddRange(run.ShareRewards);
        return response;
    }

    public GashaContinueDrawContinuousResponse ContinueContinuous(UserTransaction tx, string gashaId)
    {
        var run = ActiveRun(tx, gashaId);
        if (run.StepType == GashaContinuousStepType.Result)
        {
            throw GameErrorException.Invalid($"gasha {gashaId} has ended");
        }
        if (run.StepType == GashaContinuousStepType.Continued)
        {
            DrawRound(tx, gashaId, run, ContinuousRates(gashaId));
        }
        var response = new GashaContinueDrawContinuousResponse { StepType = run.StepType };
        response.DrawResults.AddRange(run.DrawResults);
        return response;
    }

    public GashaResumeContinuousResponse ResumeContinuous(UserTransaction tx, string gashaId)
    {
        return ActiveRun(tx, gashaId);
    }

    public GashaFinishContinuousResponse FinishContinuous(UserTransaction tx, string gashaId)
    {
        if (Run(tx, gashaId) is { } run)
        {
            if (run.StepType != GashaContinuousStepType.Result)
            {
                throw GameErrorException.Invalid($"gasha {gashaId} is still in progress");
            }
            tx.DeleteLocal(ContinuousRunTable, gashaId);
            tx.DeleteLocal(ContinuousMissTable, gashaId);
        }
        return new GashaFinishContinuousResponse { StepType = GashaContinuousStepType.Finish };
    }

    private Common.GashaContinuous Continuous(UserTransaction tx, string gashaId)
    {
        var state = tx.FindLocal<Common.GashaContinuous>(ContinuousBestTable, gashaId) ?? new Common.GashaContinuous();
        state.IsContinued = Run(tx, gashaId) is not null;
        return state;
    }

    private void DrawRound(UserTransaction tx, string gashaId, GashaResumeContinuousResponse run, DefaultGashaProbability rates)
    {
        var normal = Entries(rates.Probability);
        var fix = rates.FixProbability is null ? normal : Entries(rates.FixProbability);
        var guaranteed = rates.GuaranteedProbability is null ? normal.Where(e => e.IsSsr).ToList() : Entries(rates.GuaranteedProbability);
        var misses = tx.FindLocal<Int32Value>(ContinuousMissTable, gashaId)?.Value ?? 0;
        var draws = run.ContinuousProgress.NextDrawRewardCount;
        run.DrawResults.Clear();
        for (var i = 1; i <= draws; i++)
        {
            var entry = Pick(misses >= MissesBeforeGuarantee ? guaranteed : i % DrawsPerFixedSlot == 0 ? fix : normal);
            misses = entry.IsSsr ? 0 : misses + 1;
            var result = Provide(tx, entry);
            run.DrawResults.Add(result);
            if (entry.IsSsr)
            {
                run.ShareRewards.Add(new Common.Reward { ResourceType = result.Result.ResourceType, ResourceId = result.Result.ResourceId, Quantity = 1 });
            }
        }
        run.StepType = GashaContinuousStepType.Drew;
        run.ContinuousProgress.ContinuedDrawRewardCount += draws;
        run.ContinuousProgress.NextDrawRewardCount = 0;
        tx.PutLocal(ContinuousMissTable, new Int32Value { Value = misses }, gashaId);
        tx.PutLocal(ContinuousRunTable, run, gashaId);
        tx.Track(MissionType.IncrementGashaDrawCount, draws, [gashaId]);
        tx.MissionRefresh = true;
    }

    private bool Continues(GashaResumeContinuousResponse run)
    {
        return run.ContinuousProgress.ContinuedCount == 0
            || run.ShareRewards.Count < GuaranteedSsrCount
            || random.Next(1000) < ContinuePermil;
    }

    private DefaultGashaProbability ContinuousRates(string gashaId)
    {
        return (replay.FindExact("/client.api.Gasha/GetContinuousProbability", new GashaGetContinuousProbabilityRequest { GashaId = gashaId }) as GashaGetContinuousProbabilityResponse)?.Probability
            ?? throw GameErrorException.Invalid($"gasha {gashaId} has no recorded rates");
    }

    private static GashaResumeContinuousResponse? Run(UserTransaction tx, string gashaId)
    {
        return tx.FindLocal<GashaResumeContinuousResponse>(ContinuousRunTable, gashaId);
    }

    private static GashaResumeContinuousResponse ActiveRun(UserTransaction tx, string gashaId)
    {
        return Run(tx, gashaId) ?? throw GameErrorException.NotFound($"continuous gasha run {gashaId}");
    }

    private static bool InProgress(GashaResumeContinuousResponse? run)
    {
        return run is not null && run.StepType != GashaContinuousStepType.Result;
    }

    private string Scene(int scene)
    {
        return $"adv_gasha_continuous_{SceneCharacters[random.Next(SceneCharacters.Length)]}-{scene:00}.txt";
    }

    private int Weighted((int Value, int Weight)[] options)
    {
        var roll = random.Next(options.Sum(o => o.Weight));
        return options.First(o => (roll -= o.Weight) < 0).Value;
    }
}
