using Campus.Common.Proto.Client.Api.Common;
using Google.Protobuf;
using Microsoft.Data.Sqlite;

namespace Misuzu.Server.State;

public sealed class UserTransaction : IDisposable
{
    private const string LocalPrefix = "local.";

    private readonly SqliteConnection _connection;
    private readonly SqliteTransaction _transaction;
    private readonly long _accountId;
    private readonly Action _release;
    private readonly List<Change> _changes = [];
    private readonly Dictionary<(string Table, string Key), int> _changeIndex = [];
    private bool _committed;
    private bool _disposed;

    internal UserTransaction(SqliteConnection connection, SqliteTransaction transaction, long accountId, Action release)
    {
        _connection = connection;
        _transaction = transaction;
        _accountId = accountId;
        _release = release;
    }

    public DateTimeOffset Now { get; } = DateTimeOffset.UtcNow;

    public List<MissionEvent> MissionEvents { get; } = [];

    public bool MissionRefresh { get; set; }

    public void Track(Campus.Common.Proto.Client.Enums.MissionType type, long amount, string[]? ids1 = null, string[]? ids2 = null, string[]? ids3 = null, Campus.Common.Proto.Client.Enums.ResultGrade grade = default)
    {
        if (amount > 0)
        {
            MissionEvents.Add(new MissionEvent(type, amount, ids1 ?? [], ids2 ?? [], ids3 ?? [], grade));
        }
    }

    public T? Find<T>(params object[] key) where T : class, IMessage<T>
    {
        return (T?)Read(UserTables.For<T>(), UserTables.Key(key));
    }

    public T Single<T>() where T : class, IMessage<T>, new()
    {
        var table = UserTables.For<T>();
        if (table.IsList)
        {
            throw new InvalidOperationException($"{table.Name} is a list table");
        }
        return (T?)Read(table, "") ?? new T();
    }

    public IReadOnlyList<T> All<T>() where T : class, IMessage<T>
    {
        var table = UserTables.For<T>();
        using var command = Command("SELECT data FROM user_rows WHERE account_id = $account AND table_name = $table ORDER BY rowid");
        command.Parameters.AddWithValue("$table", table.Name);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add((T)table.Parse((byte[])reader[0]));
        }
        return rows;
    }

    public void Put<T>(T row) where T : class, IMessage<T>
    {
        var table = UserTables.For<T>();
        var key = table.KeyOf(row);
        using var command = Command("""
            INSERT INTO user_rows (account_id, table_name, row_key, data) VALUES ($account, $table, $key, $data)
            ON CONFLICT (account_id, table_name, row_key) DO UPDATE SET data = excluded.data
            """);
        command.Parameters.AddWithValue("$table", table.Name);
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$data", row.ToByteArray());
        command.ExecuteNonQuery();
        Record(new Change(table, key, row.Clone(), false));
    }

    public void Delete<T>(T row) where T : class, IMessage<T>
    {
        var table = UserTables.For<T>();
        var key = table.KeyOf(row);
        using var command = Command("DELETE FROM user_rows WHERE account_id = $account AND table_name = $table AND row_key = $key");
        command.Parameters.AddWithValue("$table", table.Name);
        command.Parameters.AddWithValue("$key", key);
        command.ExecuteNonQuery();
        Record(new Change(table, key, table.KeyOnly(row), true));
    }

    public int DeleteAll(UserTable table)
    {
        if (!table.IsList)
        {
            throw new InvalidOperationException($"{table.Name} is not a list table");
        }
        var rows = new List<IMessage>();
        using (var select = Command("SELECT data FROM user_rows WHERE account_id = $account AND table_name = $table"))
        {
            select.Parameters.AddWithValue("$table", table.Name);
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(table.Parse((byte[])reader[0]));
            }
        }
        using (var delete = Command("DELETE FROM user_rows WHERE account_id = $account AND table_name = $table"))
        {
            delete.Parameters.AddWithValue("$table", table.Name);
            delete.ExecuteNonQuery();
        }
        foreach (var row in rows)
        {
            Record(new Change(table, table.KeyOf(row), table.KeyOnly(row), true));
        }
        return rows.Count;
    }

    public T? FindLocal<T>(string table, params object[] key) where T : class, IMessage<T>, new()
    {
        using var command = Command("SELECT data FROM user_rows WHERE account_id = $account AND table_name = $table AND row_key = $key");
        command.Parameters.AddWithValue("$table", LocalPrefix + table);
        command.Parameters.AddWithValue("$key", UserTables.Key(key));
        return command.ExecuteScalar() is byte[] data ? new MessageParser<T>(() => new T()).ParseFrom(data) : null;
    }

    public IReadOnlyList<T> AllLocal<T>(string table) where T : class, IMessage<T>, new()
    {
        using var command = Command("SELECT data FROM user_rows WHERE account_id = $account AND table_name = $table ORDER BY rowid");
        command.Parameters.AddWithValue("$table", LocalPrefix + table);
        using var reader = command.ExecuteReader();
        var parser = new MessageParser<T>(() => new T());
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(parser.ParseFrom((byte[])reader[0]));
        }
        return rows;
    }

    public void PutLocal<T>(string table, T row, params object[] key) where T : class, IMessage<T>
    {
        using var command = Command("""
            INSERT INTO user_rows (account_id, table_name, row_key, data) VALUES ($account, $table, $key, $data)
            ON CONFLICT (account_id, table_name, row_key) DO UPDATE SET data = excluded.data
            """);
        command.Parameters.AddWithValue("$table", LocalPrefix + table);
        command.Parameters.AddWithValue("$key", UserTables.Key(key));
        command.Parameters.AddWithValue("$data", row.ToByteArray());
        command.ExecuteNonQuery();
    }

    public void DeleteLocal(string table, params object[] key)
    {
        using var command = Command("DELETE FROM user_rows WHERE account_id = $account AND table_name = $table AND row_key = $key");
        command.Parameters.AddWithValue("$table", LocalPrefix + table);
        command.Parameters.AddWithValue("$key", UserTables.Key(key));
        command.ExecuteNonQuery();
    }

    public UserData Snapshot()
    {
        var data = new UserData();
        using var command = Command("SELECT table_name, data FROM user_rows WHERE account_id = $account ORDER BY rowid");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (UserTables.FindByName(reader.GetString(0)) is { } table)
            {
                table.AddTo(data, table.Parse((byte[])reader[1]));
            }
        }
        return data;
    }

    public Response Commit()
    {
        _transaction.Commit();
        _committed = true;

        var response = new Response { UpdatedData = new UserData(), DeletedData = new UserData() };
        foreach (var change in _changes)
        {
            change.Table.AddTo(change.Deleted ? response.DeletedData : response.UpdatedData, change.Row);
        }
        return response;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        try
        {
            if (!_committed)
            {
                _transaction.Rollback();
            }
            _transaction.Dispose();
        }
        finally
        {
            _release();
        }
    }

    private IMessage? Read(UserTable table, string key)
    {
        using var command = Command("SELECT data FROM user_rows WHERE account_id = $account AND table_name = $table AND row_key = $key");
        command.Parameters.AddWithValue("$table", table.Name);
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is byte[] data ? table.Parse(data) : null;
    }

    private void Record(Change change)
    {
        var id = (change.Table.Name, change.Key);
        if (_changeIndex.TryGetValue(id, out var index))
        {
            _changes[index] = change;
        }
        else
        {
            _changeIndex[id] = _changes.Count;
            _changes.Add(change);
        }
    }

    private SqliteCommand Command(string sql)
    {
        var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$account", _accountId);
        return command;
    }

    private sealed record Change(UserTable Table, string Key, IMessage Row, bool Deleted);
}
