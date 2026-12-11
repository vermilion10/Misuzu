using Campus.Common.Proto.Client.Enums;

namespace Misuzu.Server.State;

public sealed record MissionEvent(MissionType Type, long Amount, string[] Ids1, string[] Ids2, string[] Ids3, ResultGrade Grade);
