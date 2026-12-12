using System.Text;
using System.Text.RegularExpressions;

const string SignInUrl = "https://identitytoolkit.googleapis.com/v1/accounts:signInWithCustomToken?key=";
const string RefreshUrl = "https://securetoken.googleapis.com/v1/token?key=";
const string StorageUrl = "https://firebasestorage.googleapis.com/v0/b/";

var hostShape = new Regex(@"^https://api\.[A-Za-z0-9-]+\.[A-Za-z]{2,}$", RegexOptions.CultureInvariant);

if (args.Length < 2 || args[0] is not ("mode" or "update" or "patch" or "restore" or "show"))
{
    Console.WriteLine("Usage:");
    Console.WriteLine("  Misuzu.MetadataPatcher mode    <global-metadata.dat> official|capture|server [--api <url>] [--auth <url>]");
    Console.WriteLine("  Misuzu.MetadataPatcher update  <global-metadata.dat> [--api <url>] [--auth <url>]");
    Console.WriteLine("  Misuzu.MetadataPatcher show    <global-metadata.dat>");
    Console.WriteLine("  Misuzu.MetadataPatcher patch   <global-metadata.dat> <new-value> [--from <original-value>]");
    Console.WriteLine("  Misuzu.MetadataPatcher restore <global-metadata.dat>");
    return 1;
}

var path = args[1];
var backup = path + ".orig";
var previousBackup = path + ".orig.prev";
var sidecar = path + ".patch";
var options = ParseOptions(args, ["--from", "--api", "--auth"], out var positional);
var from = options.GetValueOrDefault("--from");

try
{
    return positional[0] switch
    {
        "show" => Show(),
        "restore" => Restore(),
        "mode" => Mode(positional.Length >= 3 ? positional[2] : ""),
        "update" => Mode(RecordedMode() ?? "server"),
        _ => Patch(),
    };
}
catch (IOException ex)
{
    Console.WriteLine($"{ex.Message}");
    Console.WriteLine("Close the game before changing its metadata.");
    return 1;
}

int Show()
{
    var meta = File.ReadAllBytes(path);
    if (IsNewOriginal(meta))
    {
        Console.WriteLine("The game file is a newer original than the backup (a game update). Run update or mode to patch it.");
    }
    var original = File.Exists(backup) && !IsNewOriginal(meta) ? File.ReadAllBytes(backup) : meta;
    var indices = ReadSidecar(sidecar);
    var host = FindLiteral(original, from, hostShape, out var problem);
    if (host >= 0 && !indices.Contains(host))
    {
        indices.Insert(0, host);
    }
    if (indices.Count == 0)
    {
        Console.WriteLine(problem);
    }
    foreach (var index in indices)
    {
        var before = ReadLiteral(original, index);
        var now = ReadLiteral(meta, index);
        Console.WriteLine(before == now ? $"literal #{index}: {now}" : $"literal #{index}: {before} -> {now}");
    }
    Console.WriteLine($"mode: {DetectMode(meta, original)}");
    Console.WriteLine($"backup: {(File.Exists(backup) ? backup : "none")}");
    return 0;
}

int Restore()
{
    if (!File.Exists(backup))
    {
        Console.WriteLine($"No backup at {backup}");
        return 1;
    }
    if (IsNewOriginal(File.ReadAllBytes(path)))
    {
        Console.WriteLine("The game file is already an unpatched original, newer than the backup; leaving it as it is");
        File.Delete(sidecar);
        return 0;
    }
    File.Copy(backup, path, overwrite: true);
    File.Delete(sidecar);
    Console.WriteLine($"Restored {path} from {backup}");
    return 0;
}

int Mode(string mode)
{
    if (mode is not ("official" or "capture" or "server"))
    {
        Console.WriteLine("mode needs one of: official, capture, server");
        return 1;
    }
    if (mode == "official")
    {
        if (!File.Exists(backup) || IsNewOriginal(File.ReadAllBytes(path)))
        {
            Console.WriteLine("The metadata is already the original");
            File.Delete(sidecar);
            return 0;
        }
        Restore();
        Console.WriteLine("mode: official");
        return 0;
    }

    var api = options.GetValueOrDefault("--api") ?? "http://127.0.0.1:50051";
    var auth = (options.GetValueOrDefault("--auth") ?? "http://127.0.0.1:50052").TrimEnd('/');
    var patches = new List<(string? From, string Value)> { (null, api.TrimEnd('/')) };
    if (mode == "server")
    {
        patches.Add((SignInUrl, $"{auth}/v1/accounts:signInWithCustomToken?key="));
        patches.Add((RefreshUrl, $"{auth}/v1/token?key="));
        patches.Add((StorageUrl, $"{auth}/v0/b/"));
    }

    var current = File.ReadAllBytes(path);
    var original = Original(current);
    var meta = original.ToArray();
    var indices = new List<int>();
    foreach (var (literal, value) in patches)
    {
        var index = FindLiteral(original, literal, hostShape, out var problem);
        if (index < 0)
        {
            Console.WriteLine(problem);
            return 1;
        }
        var error = Apply(meta, original, index, value);
        if (error is not null)
        {
            Console.WriteLine(error);
            return 1;
        }
        indices.Add(index);
        Console.WriteLine($"literal #{index}: {ReadLiteral(original, index)} -> {value}");
    }

    if (!File.Exists(backup))
    {
        File.WriteAllBytes(backup, original);
        Console.WriteLine($"Backup written to {backup}");
    }
    File.WriteAllBytes(path, meta);
    File.WriteAllLines(sidecar, [$"mode={mode}", .. indices.Select(i => i.ToString())]);
    Console.WriteLine($"mode: {mode}");
    return 0;
}

int Patch()
{
    if (positional.Length < 3)
    {
        Console.WriteLine("patch needs the new value");
        return 1;
    }

    var replacement = positional[2];
    var original = Original(File.ReadAllBytes(path));
    var meta = File.Exists(sidecar) ? File.ReadAllBytes(path) : original.ToArray();
    var index = FindLiteral(original, from, hostShape, out var problem);
    if (index < 0)
    {
        Console.WriteLine(problem);
        return 1;
    }

    var error = Apply(meta, original, index, replacement);
    if (error is not null)
    {
        Console.WriteLine(error);
        return 1;
    }

    if (!File.Exists(backup))
    {
        File.WriteAllBytes(backup, original);
        Console.WriteLine($"Backup written to {backup}");
    }
    File.WriteAllBytes(path, meta);

    var indices = ReadSidecar(sidecar);
    if (!indices.Contains(index))
    {
        indices.Add(index);
    }
    File.WriteAllLines(sidecar, indices.Select(i => i.ToString()));
    Console.WriteLine($"literal #{index}: {ReadLiteral(original, index)} -> {replacement}");
    return 0;
}

bool IsNewOriginal(byte[] current)
{
    if (!File.Exists(backup) || FindLiteral(current, null, hostShape, out _) < 0)
    {
        return false;
    }
    return !current.AsSpan().SequenceEqual(File.ReadAllBytes(backup));
}

byte[] Original(byte[] current)
{
    if (!File.Exists(backup))
    {
        return current.ToArray();
    }
    if (!IsNewOriginal(current))
    {
        return File.ReadAllBytes(backup);
    }
    File.Copy(backup, previousBackup, overwrite: true);
    File.WriteAllBytes(backup, current);
    File.Delete(sidecar);
    Console.WriteLine($"Game update detected: the new original is now the backup ({backup}); the old one is kept as {previousBackup}");
    return current.ToArray();
}

string? RecordedMode()
{
    return File.Exists(sidecar)
        ? File.ReadAllLines(sidecar).FirstOrDefault(line => line.StartsWith("mode=", StringComparison.Ordinal))?[5..]
        : null;
}

string DetectMode(byte[] meta, byte[] original)
{
    var (table, _) = Tables(original);
    var changed = false;
    for (var i = 0; i < table.Size / 8 && !changed; i++)
    {
        changed = Entry(meta, table, i) != Entry(original, table, i) || ReadLiteral(meta, i) != ReadLiteral(original, i);
    }
    if (!changed)
    {
        return "official";
    }
    return RecordedMode() ?? "custom";
}

static Dictionary<string, string> ParseOptions(string[] args, string[] names, out string[] positional)
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    var rest = new List<string>();
    for (var i = 0; i < args.Length; i++)
    {
        if (names.Contains(args[i]) && i + 1 < args.Length)
        {
            options[args[i]] = args[++i];
        }
        else
        {
            rest.Add(args[i]);
        }
    }
    positional = [.. rest];
    return options;
}

static string? Apply(byte[] meta, byte[] original, int index, string replacement)
{
    var (table, data) = Tables(original);
    var (length, dataIndex) = Entry(original, table, index);
    var bytes = Encoding.UTF8.GetBytes(replacement);
    if (bytes.Length > length)
    {
        return $"{replacement} is {bytes.Length} bytes; literal #{index} holds at most {length}";
    }

    var overlap = FindOverlap(original, table, index, dataIndex, length);
    if (overlap >= 0)
    {
        return $"Literal #{overlap} shares bytes with literal #{index}; refusing to patch";
    }

    var start = data.Offset + dataIndex;
    Array.Clear(meta, start, (int)length);
    bytes.CopyTo(meta, start);
    BitConverter.TryWriteBytes(meta.AsSpan(table.Offset + index * 8), (uint)bytes.Length);
    return null;
}

static List<int> ReadSidecar(string sidecar)
{
    if (!File.Exists(sidecar))
    {
        return [];
    }
    return File.ReadAllLines(sidecar)
        .Select(line => int.TryParse(line.Trim(), out var i) ? i : -1)
        .Where(i => i >= 0)
        .ToList();
}

static ((int Offset, int Size) Table, (int Offset, int Size) Data) Tables(byte[] meta)
{
    if (BitConverter.ToUInt32(meta, 0) != 0xFAB11BAF)
    {
        throw new InvalidDataException("Not an IL2CPP global-metadata.dat");
    }
    return ((BitConverter.ToInt32(meta, 8), BitConverter.ToInt32(meta, 12)),
            (BitConverter.ToInt32(meta, 16), BitConverter.ToInt32(meta, 20)));
}

static (uint Length, int DataIndex) Entry(byte[] meta, (int Offset, int Size) table, int index)
{
    var at = table.Offset + index * 8;
    return (BitConverter.ToUInt32(meta, at), BitConverter.ToInt32(meta, at + 4));
}

static string ReadLiteral(byte[] meta, int index)
{
    var (table, data) = Tables(meta);
    var (length, dataIndex) = Entry(meta, table, index);
    return Encoding.UTF8.GetString(meta, data.Offset + dataIndex, (int)length);
}

static int FindLiteral(byte[] meta, string? from, Regex hostShape, out string problem)
{
    problem = "";
    var (table, _) = Tables(meta);
    var matches = new List<int>();
    for (var i = 0; i < table.Size / 8; i++)
    {
        var value = ReadLiteral(meta, i);
        if (from is null ? hostShape.IsMatch(value) : value == from)
        {
            matches.Add(i);
        }
    }

    if (matches.Count == 1)
    {
        return matches[0];
    }

    problem = matches.Count == 0
        ? from is null ? "API host literal not found; name the original value with --from" : $"No literal equals {from}"
        : $"{matches.Count} matching literals ({string.Join(", ", matches.Select(i => $"#{i}"))}); name the original value with --from";
    return -1;
}

static int FindOverlap(byte[] meta, (int Offset, int Size) table, int self, int start, uint length)
{
    var end = start + (int)length;
    for (var i = 0; i < table.Size / 8; i++)
    {
        if (i == self)
        {
            continue;
        }
        var (len, idx) = Entry(meta, table, i);
        if (idx < end && idx + len > start)
        {
            return i;
        }
    }
    return -1;
}
