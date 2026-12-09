using System.Text;
using System.Text.RegularExpressions;

var hostShape = new Regex(@"^https://api\.[A-Za-z0-9-]+\.[A-Za-z]{2,}$", RegexOptions.CultureInvariant);

if (args.Length < 2 || args[0] is not ("patch" or "restore" or "show"))
{
    Console.WriteLine("Usage:");
    Console.WriteLine("  Misuzu.MetadataPatcher show    <global-metadata.dat>");
    Console.WriteLine("  Misuzu.MetadataPatcher patch   <global-metadata.dat> <new-value> [--from <original-value>]");
    Console.WriteLine("  Misuzu.MetadataPatcher restore <global-metadata.dat>");
    return 1;
}

var path = args[1];
var backup = path + ".orig";
var sidecar = path + ".patch";
var fromIndex = Array.IndexOf(args, "--from");
var from = fromIndex >= 0 && fromIndex + 1 < args.Length ? args[fromIndex + 1] : null;
var positional = args.Where((_, i) => fromIndex < 0 || (i != fromIndex && i != fromIndex + 1)).ToArray();

switch (positional[0])
{
    case "show":
    {
        var meta = File.ReadAllBytes(path);
        var original = File.Exists(backup) ? File.ReadAllBytes(backup) : meta;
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
        Console.WriteLine($"backup: {(File.Exists(backup) ? backup : "none")}");
        return 0;
    }
    case "restore":
    {
        if (!File.Exists(backup))
        {
            Console.WriteLine($"No backup at {backup}");
            return 1;
        }
        File.Copy(backup, path, overwrite: true);
        File.Delete(sidecar);
        Console.WriteLine($"Restored {path} from {backup}");
        return 0;
    }
    default:
    {
        if (positional.Length < 3)
        {
            Console.WriteLine("patch needs the new value");
            return 1;
        }

        var replacement = positional[2];
        var meta = File.ReadAllBytes(path);
        var original = File.Exists(backup) ? File.ReadAllBytes(backup) : meta.ToArray();
        var index = FindLiteral(original, from, hostShape, out var problem);
        if (index < 0)
        {
            Console.WriteLine(problem);
            return 1;
        }

        var (table, data) = Tables(original);
        var (length, dataIndex) = Entry(original, table, index);
        var bytes = Encoding.UTF8.GetBytes(replacement);
        if (bytes.Length > length)
        {
            Console.WriteLine($"New value is {bytes.Length} bytes; it must fit in {length} bytes");
            return 1;
        }

        var overlap = FindOverlap(original, table, index, dataIndex, length);
        if (overlap >= 0)
        {
            Console.WriteLine($"Literal #{overlap} shares bytes with literal #{index}; refusing to patch");
            return 1;
        }

        if (!File.Exists(backup))
        {
            File.Copy(path, backup);
            Console.WriteLine($"Backup written to {backup}");
        }

        var start = data.Offset + dataIndex;
        Array.Clear(meta, start, (int)length);
        bytes.CopyTo(meta, start);
        BitConverter.TryWriteBytes(meta.AsSpan(table.Offset + index * 8), (uint)bytes.Length);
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
