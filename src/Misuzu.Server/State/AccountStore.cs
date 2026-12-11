using Campus.Common.Proto.Client.Api.Common;
using Google.Protobuf;
using Microsoft.Data.Sqlite;

namespace Misuzu.Server.State;

public sealed class AccountStore : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AccountStore(string path)
    {
        Path = path;
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _connection.Open();
        Execute("PRAGMA journal_mode = WAL;");
        Execute("""
            CREATE TABLE IF NOT EXISTS accounts (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                user_key TEXT NOT NULL UNIQUE,
                created_at INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS user_rows (
                account_id INTEGER NOT NULL REFERENCES accounts (id),
                table_name TEXT NOT NULL,
                row_key TEXT NOT NULL,
                data BLOB NOT NULL,
                PRIMARY KEY (account_id, table_name, row_key)
            );
            """);
    }

    public string Path { get; }

    public long? FindAccount(string userKey)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT id FROM accounts WHERE user_key = $key";
        command.Parameters.AddWithValue("$key", userKey);
        return command.ExecuteScalar() is long id ? id : null;
    }

    public long CreateAccount(string userKey, UserData seed)
    {
        _gate.Wait();
        try
        {
            using var transaction = _connection.BeginTransaction();
            using var insert = _connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO accounts (user_key, created_at) VALUES ($key, $now) RETURNING id";
            insert.Parameters.AddWithValue("$key", userKey);
            insert.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var id = (long)insert.ExecuteScalar()!;

            using var row = _connection.CreateCommand();
            row.Transaction = transaction;
            row.CommandText = "INSERT INTO user_rows (account_id, table_name, row_key, data) VALUES ($account, $table, $key, $data)";
            var account = row.Parameters.Add("$account", SqliteType.Integer);
            var table = row.Parameters.Add("$table", SqliteType.Text);
            var key = row.Parameters.Add("$key", SqliteType.Text);
            var data = row.Parameters.Add("$data", SqliteType.Blob);
            account.Value = id;
            foreach (var userTable in UserTables.All)
            {
                foreach (var message in userTable.RowsOf(seed))
                {
                    table.Value = userTable.Name;
                    key.Value = userTable.KeyOf(message);
                    data.Value = message.ToByteArray();
                    row.ExecuteNonQuery();
                }
            }
            transaction.Commit();
            return id;
        }
        finally
        {
            _gate.Release();
        }
    }

    public long CountRows(long accountId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM user_rows WHERE account_id = $account";
        command.Parameters.AddWithValue("$account", accountId);
        return (long)command.ExecuteScalar()!;
    }

    public async Task<UserTransaction> BeginAsync(long accountId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return new UserTransaction(_connection, _connection.BeginTransaction(), accountId, () => _gate.Release());
        }
        catch
        {
            _gate.Release();
            throw;
        }
    }

    public void Export(long accountId, string path)
    {
        _gate.Wait();
        try
        {
            Attach(path);
            try
            {
                Execute("""
                    CREATE TABLE snapshot.user_rows (
                        account_id INTEGER NOT NULL,
                        table_name TEXT NOT NULL,
                        row_key TEXT NOT NULL,
                        data BLOB NOT NULL,
                        PRIMARY KEY (account_id, table_name, row_key)
                    );
                    """);
                using var copy = _connection.CreateCommand();
                copy.CommandText = "INSERT INTO snapshot.user_rows SELECT account_id, table_name, row_key, data FROM main.user_rows WHERE account_id = $account";
                copy.Parameters.AddWithValue("$account", accountId);
                copy.ExecuteNonQuery();
            }
            finally
            {
                Execute("DETACH DATABASE snapshot;");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public long Import(long accountId, string path)
    {
        _gate.Wait();
        try
        {
            Attach(path);
            try
            {
                using var transaction = _connection.BeginTransaction();
                using var source = _connection.CreateCommand();
                source.Transaction = transaction;
                source.CommandText = "SELECT MIN(account_id) FROM snapshot.user_rows";
                if (source.ExecuteScalar() is not long sourceId)
                {
                    throw new InvalidOperationException($"{System.IO.Path.GetFileName(path)} holds no account rows");
                }
                using var clear = _connection.CreateCommand();
                clear.Transaction = transaction;
                clear.CommandText = "DELETE FROM main.user_rows WHERE account_id = $account";
                clear.Parameters.AddWithValue("$account", accountId);
                clear.ExecuteNonQuery();
                using var copy = _connection.CreateCommand();
                copy.Transaction = transaction;
                copy.CommandText = "INSERT INTO main.user_rows SELECT $account, table_name, row_key, data FROM snapshot.user_rows WHERE account_id = $source";
                copy.Parameters.AddWithValue("$account", accountId);
                copy.Parameters.AddWithValue("$source", sourceId);
                var rows = copy.ExecuteNonQuery();
                transaction.Commit();
                return rows;
            }
            finally
            {
                Execute("DETACH DATABASE snapshot;");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Attach(string path)
    {
        using var attach = _connection.CreateCommand();
        attach.CommandText = "ATTACH DATABASE $path AS snapshot";
        attach.Parameters.AddWithValue("$path", path);
        attach.ExecuteNonQuery();
    }

    public void Dispose()
    {
        _connection.Dispose();
        _gate.Dispose();
    }

    private void Execute(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
