namespace Misuzu.Server.State;

public sealed class LocalAccount(AccountStore store, long id)
{
    public long Id => id;

    public Task<UserTransaction> BeginAsync(CancellationToken cancellationToken = default)
    {
        return store.BeginAsync(id, cancellationToken);
    }
}
