using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;

namespace Misuzu.Server.Images;

public sealed class AssetCatalog
{
    private const int MaskedLength = 256;
    private const int ChecksumLength = 16;
    private static readonly byte[] Key = MD5.HashData("1nuv9td1bw1udefk"u8);
    private static readonly byte[] Vector = MD5.HashData("LvAUtf+tnz"u8);

    private readonly Dictionary<string, Entry> _bundles = new(StringComparer.Ordinal);
    private readonly string _files;

    private AssetCatalog(string files)
    {
        _files = files;
    }

    public sealed record Entry(int Id, string Name, string Hash, string ObjectName);

    public int Count => _bundles.Count;

    public string DownloadFormat { get; private set; } = "";

    public static string? Newest(string installPath)
    {
        var root = Path.Combine(installPath, "octo", "pdb");
        return installPath.Length > 0 && Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "octocacheevai", SearchOption.AllDirectories).MaxBy(File.GetLastWriteTimeUtc)
            : null;
    }

    public static AssetCatalog Load(string path)
    {
        var application = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path)))!;
        var catalog = new AssetCatalog(Path.GetFullPath(Path.Combine(path, "..", "..", "..", "..", "v1", application)));
        using var aes = Aes.Create();
        aes.Key = Key;
        var plain = aes.DecryptCbc(ReadShared(path).AsSpan(1), Vector, PaddingMode.PKCS7);
        if (!MD5.HashData(plain.AsSpan(ChecksumLength)).AsSpan().SequenceEqual(plain.AsSpan(0, ChecksumLength)))
        {
            throw new InvalidDataException("the asset list does not match its checksum");
        }
        var input = new CodedInputStream(plain, ChecksumLength, plain.Length - ChecksumLength);
        while (input.ReadTag() is not 0 and var tag)
        {
            switch (tag)
            {
                case 2 << 3 | 2:
                    var entry = ReadEntry(input.ReadBytes());
                    catalog._bundles[entry.Name] = entry;
                    break;
                case 5 << 3 | 2:
                    catalog.DownloadFormat = input.ReadString();
                    break;
                default:
                    input.SkipLastField();
                    break;
            }
        }
        return catalog;
    }

    public bool Has(string name) => _bundles.ContainsKey(name);

    public Entry? Find(string name) => _bundles.GetValueOrDefault(name);

    public byte[]? ReadLocal(Entry entry)
    {
        var folder = Convert.ToHexString(Encoding.ASCII.GetBytes($"A{entry.Id}")).ToLowerInvariant();
        var path = Path.Combine(_files, (entry.Id % 10).ToString(), folder, entry.Hash);
        return File.Exists(path) ? ReadShared(path) : null;
    }

    public static bool Matches(Entry entry, byte[] data)
    {
        return Convert.ToHexString(MD5.HashData(data)).Equals(entry.Hash, StringComparison.OrdinalIgnoreCase);
    }

    public static byte[] Unmask(string name, byte[] data)
    {
        if (data.AsSpan().StartsWith("UnityFS"u8))
        {
            return data;
        }
        var text = Encoding.UTF8.GetBytes(name);
        var mask = new byte[text.Length * 2];
        for (var i = 0; i < text.Length; i++)
        {
            mask[i * 2] = text[i];
            mask[^(i * 2 + 1)] = (byte)~text[i];
        }
        var mix = mask.Aggregate((byte)0x9b, (current, value) => (byte)((byte)(current >> 1 | current << 7) ^ value));
        var plain = (byte[])data.Clone();
        for (var i = 0; i < Math.Min(MaskedLength, plain.Length); i++)
        {
            plain[i] ^= (byte)(mask[i % mask.Length] ^ mix);
        }
        return plain;
    }

    private static Entry ReadEntry(ByteString data)
    {
        var id = 0;
        string name = "", hash = "", objectName = "";
        var input = data.CreateCodedInput();
        while (input.ReadTag() is not 0 and var tag)
        {
            switch (tag)
            {
                case 1 << 3:
                    id = input.ReadInt32();
                    break;
                case 3 << 3 | 2:
                    name = input.ReadString();
                    break;
                case 10 << 3 | 2:
                    hash = input.ReadString();
                    break;
                case 11 << 3 | 2:
                    objectName = input.ReadString();
                    break;
                default:
                    input.SkipLastField();
                    break;
            }
        }
        return new Entry(id, name, hash, objectName);
    }

    private static byte[] ReadShared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }
}
