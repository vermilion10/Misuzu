using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.State;

namespace Misuzu.Server.Admin;

public static class AdminSettings
{
    private const string Table = "Admin";

    public static bool OwnEverything(UserTransaction tx) => tx.FindLocal<BoolValue>(Table, "ownEverything")?.Value == true;

    public static void SetOwnEverything(UserTransaction tx, bool value) => tx.PutLocal(Table, new BoolValue { Value = value }, "ownEverything");
}
