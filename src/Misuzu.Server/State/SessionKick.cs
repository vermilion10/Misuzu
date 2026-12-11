namespace Misuzu.Server.State;

public sealed class SessionKick
{
    public const string Message = "Your account was changed on the admin page. Returning to the title screen to load it.";

    private static readonly string[] Passthrough = ["/client.api.System/", "/client.api.Auth/", "/client.api.Master/"];
    private static readonly string[] Reloads = ["/client.api.User/Get", "/client.api.Home/Login"];

    private int _pending;

    public void Request() => Interlocked.Exchange(ref _pending, 1);

    public bool ShouldKick(string path)
    {
        if (Volatile.Read(ref _pending) == 0 || Passthrough.Any(p => path.StartsWith(p, StringComparison.Ordinal)))
        {
            return false;
        }
        var kick = !Reloads.Contains(path, StringComparer.Ordinal);
        Interlocked.Exchange(ref _pending, 0);
        return kick;
    }
}
