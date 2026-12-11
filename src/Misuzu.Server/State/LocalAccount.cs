namespace Misuzu.Server.State;

public sealed class LocalAccount(AccountStore store, long id)
{
    public long Id => id;

    public string DatabasePath => store.Path;

    public void Export(string path) => store.Export(id, path);

    public long Import(string path) => store.Import(id, path);

    public Task<UserTransaction> BeginAsync(CancellationToken cancellationToken = default)
    {
        return store.BeginAsync(id, cancellationToken);
    }
}
