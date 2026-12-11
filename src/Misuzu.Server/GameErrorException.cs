using Campus.Common.Proto.Client.Enums;

namespace Misuzu.Server;

public sealed class GameErrorException(ErrorCode code, string detail, string action = "title", string? message = null)
    : Exception(detail)
{
    public const string DefaultMessage = "エラーが発生しました";

    public ErrorCode Code => code;

    public string Action => action;

    public string DisplayMessage => message ?? DefaultMessage;

    public int GrpcStatus => code switch
    {
        ErrorCode.InvalidArgument => 3,
        ErrorCode.NotFound => 5,
        ErrorCode.PermissionDenied => 7,
        ErrorCode.Unauthenticated => 16,
        _ => 13,
    };

    public static GameErrorException NotFound(string what)
    {
        return new GameErrorException(ErrorCode.NotFound, $"{what} not found");
    }

    public static GameErrorException Invalid(string what)
    {
        return new GameErrorException(ErrorCode.InvalidArgument, what);
    }
}
