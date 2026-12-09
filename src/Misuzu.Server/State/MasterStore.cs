using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Campus.Common.Proto.Client.Api;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Microsoft.Data.Sqlite;
using MasterOptions = Campus.Common.Proto.Client.Master.Common.OptionsExtensions;

namespace Misuzu.Server.State;

public sealed class MasterStore
{
    private const int PageSize = 4096;
    private const int ReserveSize = 80;
    private const int SaltSize = 16;
    private static readonly byte[] SqliteHeader = "SQLite format 3\0"u8.ToArray();

    private readonly ConcurrentDictionary<System.Type, object> _tables = new();
    private readonly Dictionary<string, MasterGetResponse.Types.MasterTagPack> _packs = new(StringComparer.Ordinal);

    public MasterStore(MasterGetResponse? master, string clientDataPath, string directory, ILogger logger)
    {
        Version = master?.MasterTag?.Version ?? "";
        Directory = Version.Length > 0 ? Path.Combine(directory, Version) : directory;
        if (master?.MasterTag is null)
        {
            logger.LogWarning("No recorded Master.Get; master data is unavailable");
            return;
        }

        System.IO.Directory.CreateDirectory(Directory);
        var cache = clientDataPath.Length > 0 ? Path.Combine(clientDataPath, Md5Hex("master").ToLowerInvariant()) : "";
        var cached = System.IO.Directory.Exists(cache) ? System.IO.Directory.GetFiles(cache) : [];
        int ready = 0, decrypted = 0;
        var missing = new List<string>();
        foreach (var pack in master.MasterTag.MasterTagPacks)
        {
            _packs[pack.Type] = pack;
            var target = TablePath(pack.Type);
            if (File.Exists(target) && new FileInfo(target).Length == pack.FileSize)
            {
                ready++;
                continue;
            }
            var prefix = Md5Hex(pack.Type) + "_";
            var source = cached.FirstOrDefault(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length == pack.FileSize);
            if (source is null)
            {
                missing.Add(pack.Type);
                continue;
            }
            File.WriteAllBytes(target, Decrypt(File.ReadAllBytes(source), Convert.FromHexString(pack.CryptoKey)));
            decrypted++;
        }
        TableCount = ready + decrypted;
        logger.LogInformation("Master data {Version}: {Ready} tables ready, {Decrypted} decrypted from the client cache, in {Directory}", Version, TableCount, decrypted, Directory);
        if (missing.Count > 0)
        {
            logger.LogWarning("{Count} master tables are missing from the client cache: {Tables}", missing.Count, string.Join(", ", missing.Take(10)));
        }
    }

    public string Version { get; }

    public string Directory { get; }

    public int TableCount { get; }

    public IReadOnlyList<T> All<T>() where T : class, IMessage<T>, new()
    {
        return Load<T>().Rows;
    }

    public T? Find<T>(params object[] key) where T : class, IMessage<T>, new()
    {
        return Load<T>().ByKey.GetValueOrDefault(UserTables.Key(key));
    }

    public T Get<T>(params object[] key) where T : class, IMessage<T>, new()
    {
        return Find<T>(key) ?? throw new KeyNotFoundException($"{typeof(T).Name} {string.Join("/", key)} is not in the master data");
    }

    public static byte[] Decrypt(byte[] data, byte[] key)
    {
        if (data.Length % PageSize != 0)
        {
            throw new InvalidDataException($"Encrypted master file size {data.Length} is not a multiple of {PageSize}");
        }
        using var aes = Aes.Create();
        aes.Key = key;
        var plain = new byte[data.Length];
        for (var offset = 0; offset < data.Length; offset += PageSize)
        {
            var start = offset == 0 ? SaltSize : 0;
            var iv = data.AsSpan(offset + PageSize - ReserveSize, 16);
            var body = data.AsSpan(offset + start, PageSize - ReserveSize - start);
            aes.DecryptCbc(body, iv, plain.AsSpan(offset + start), PaddingMode.None);
        }
        SqliteHeader.CopyTo(plain, 0);
        return plain;
    }

    private Table<T> Load<T>() where T : class, IMessage<T>, new()
    {
        return (Table<T>)_tables.GetOrAdd(typeof(T), _ => ReadTable<T>());
    }

    private Table<T> ReadTable<T>() where T : class, IMessage<T>, new()
    {
        var descriptor = new T().Descriptor;
        var path = TablePath(descriptor.Name);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"Master table {descriptor.Name} is not available in {Directory}");
        }
        var parser = new MessageParser<T>(() => new T());
        var keys = descriptor.Fields.InFieldNumberOrder()
            .Where(f => f.GetOptions()?.GetExtension(MasterOptions.Pk) == true)
            .ToArray();
        var rows = new List<T>();
        var byKey = new Dictionary<string, T>(StringComparer.Ordinal);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT data FROM \"{descriptor.Name}\" ORDER BY rowid";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var row = parser.ParseFrom((byte[])reader[0]);
            rows.Add(row);
            if (keys.Length > 0)
            {
                byKey.TryAdd(UserTables.Key(keys.Select(k => k.Accessor.GetValue(row))), row);
            }
        }
        return new Table<T>(rows, byKey);
    }

    private string TablePath(string type)
    {
        return Path.Combine(Directory, type + ".db");
    }

    private static string Md5Hex(string value)
    {
        return Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(value)));
    }

    private sealed record Table<T>(IReadOnlyList<T> Rows, IReadOnlyDictionary<string, T> ByKey);
}
