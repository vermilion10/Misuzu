using System.Text.RegularExpressions;
using Campus.Common.Proto.Client.Enums;
using Campus.Common.Proto.Client.Transaction;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.State;
using Master = Campus.Common.Proto.Client.Master;

namespace Misuzu.Server.Produce;

public static partial class Bonds
{
    private const string NiaClearTable = "BondNiaClears";
    private const int QuartetSelect = 3;
    private const int FinaleSelect = 4;

    public static List<int> Evaluate(ProduceRun run, ResultGrade grade, bool finished)
    {
        var p = run.Progress;
        var tx = run.Transaction;
        var unlocked = Progression.BondLevel(tx, p.CharacterId);
        var facts = new Facts(run, grade);
        var added = new List<int>();
        foreach (var level in run.Master.All<Master.CharacterDearnessLevel>().Where(d => d.CharacterId == p.CharacterId && d.DearnessLevel > unlocked).OrderBy(d => d.DearnessLevel))
        {
            if (!Met(level, facts))
            {
                break;
            }
            var story = tx.Find<UserDearnessStory>(p.CharacterId, level.DearnessLevel) ?? new UserDearnessStory { CharacterId = p.CharacterId, DearnessLevel = level.DearnessLevel };
            story.SatisfyDearnessProduceConditionSet = true;
            tx.Put(story);
            added.Add(level.DearnessLevel);
        }
        if (finished && facts.Type == ProduceType.NextIdolAudition && facts.Cleared)
        {
            tx.PutLocal(NiaClearTable, new Int32Value { Value = facts.NiaClears + 1 }, p.CharacterId);
        }
        if (added.Count > 0)
        {
            tx.MissionRefresh = true;
        }
        return added;
    }

    private static bool Met(Master.CharacterDearnessLevel level, Facts f)
    {
        var text = level.ProduceConditionDescription;
        var n = Number(text);
        return level.DearnessLevel switch
        {
            1 or 2 or 4 => true,
            3 => f.PassedMid,
            5 => f.Mids.Any(a => a.Rank == 1),
            6 or 8 => Stat(text, f) >= n,
            7 => f.Achievement(level.ProduceConditionAchievementId) >= level.ProduceConditionAchievementThreshold && (!text.Contains("中間試験") || f.PassedMid),
            9 => f.Type == ProduceType.FirstStar && f.DifficultyIndex >= 1 && f.Final is { } final && final.Rank <= Math.Max(1, n),
            10 => f.Type == ProduceType.FirstStar && f.Grade >= ResultGrade.APlus && f.TrueEnd,
            11 or 12 => f.Type == ProduceType.NextIdolAudition,
            13 => f.Type == ProduceType.NextIdolAudition && f.PassedCount >= Math.Max(1, n),
            14 => f.Type == ProduceType.NextIdolAudition && f.NiaClears >= 1 && f.PassedCount >= 2,
            15 => f.Type == ProduceType.NextIdolAudition && f.Final?.SelectNumber == QuartetSelect,
            16 or 17 => f.Type == ProduceType.NextIdolAudition && f.Final?.SelectNumber == QuartetSelect && f.FinalPassed,
            18 => f.Type == ProduceType.NextIdolAudition && f.Final?.SelectNumber == FinaleSelect,
            19 => f.Type == ProduceType.NextIdolAudition && f.Final?.SelectNumber == FinaleSelect && f.FinalPassed,
            20 => f.Type == ProduceType.NextIdolAudition && f.Final?.SelectNumber == FinaleSelect && f.FinalPassed && f.Cleared,
            21 => true,
            >= 22 and <= 27 => f.Cleared && f.DearnessPoint >= level.DearnessPointThreshold,
            28 or 29 => f.Selection,
            30 or 31 or 32 => f.Selection && f.PassedCount >= Math.Max(1, n),
            33 => f.Selection && f.Cleared,
            34 or 35 => f.HifFinal,
            36 => f.HifFinal && f.Final?.Rank == 1,
            37 => f.HifFinal && f.Final?.Rank == 1 && f.Cleared,
            _ => false,
        };
    }

    private static int Stat(string text, Facts f)
    {
        return text.Contains("ボーカル") ? f.Vocal : text.Contains("ダンス") ? f.Dance : text.Contains("ビジュアル") ? f.Visual : 0;
    }

    private static int Number(string text)
    {
        var match = Digits().Match(text);
        return match.Success ? int.Parse(match.Value) : 0;
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    private sealed class Facts
    {
        private readonly ProduceRun _run;

        public Facts(ProduceRun run, ResultGrade grade)
        {
            _run = run;
            var p = run.Progress;
            var group = run.Master.All<Master.ProduceGroup>().FirstOrDefault(g => g.Id == p.ProduceGroupId);
            Type = group?.Type ?? ProduceType.Unknown;
            DifficultyIndex = group?.ProduceIds.IndexOf(p.ProduceId) ?? 0;
            Grade = grade;
            Cleared = !p.IsFailedProduce;
            TrueEnd = p.LiveType == ProduceLiveType.TrueEnd;
            Vocal = p.Vocal;
            Dance = p.Dance;
            Visual = p.Visual;
            Mids = p.Auditions.Where(a => a.AuditionStepType is ProduceStepType.AuditionMid1 or ProduceStepType.AuditionMid2).ToList();
            Final = p.Auditions.LastOrDefault(a => a.AuditionStepType == ProduceStepType.AuditionFinal);
            PassedMid = Mids.Any(Passed);
            PassedCount = p.Auditions.Count(Passed);
            FinalPassed = Final is not null && Passed(Final);
            Selection = SelectionMemories.IsSelection(run);
            HifFinal = Hif.IsFinal(run);
            DearnessPoint = run.Transaction.Find<UserCharacter>(p.CharacterId)?.DearnessPoint ?? 0;
            NiaClears = run.Transaction.FindLocal<Int32Value>(NiaClearTable, p.CharacterId)?.Value ?? 0;
        }

        public ProduceType Type { get; }
        public int DifficultyIndex { get; }
        public ResultGrade Grade { get; }
        public bool Cleared { get; }
        public bool TrueEnd { get; }
        public int Vocal { get; }
        public int Dance { get; }
        public int Visual { get; }
        public List<UserProduceProgress.Types.AuditionResult> Mids { get; }
        public UserProduceProgress.Types.AuditionResult? Final { get; }
        public bool PassedMid { get; }
        public int PassedCount { get; }
        public bool FinalPassed { get; }
        public bool Selection { get; }
        public bool HifFinal { get; }
        public int DearnessPoint { get; }
        public int NiaClears { get; }

        public long Achievement(string missionId)
        {
            return missionId.Length == 0 ? 0 : _run.Transaction.Find<UserMission>(missionId)?.Progress ?? 0;
        }

        private bool Passed(UserProduceProgress.Types.AuditionResult result)
        {
            var threshold = Audition.Difficulty(_run, result.AuditionStepType, result.SelectNumber)?.RankThreshold ?? 1;
            return result.Rank > 0 && result.Rank <= Math.Max(1, threshold);
        }
    }
}
