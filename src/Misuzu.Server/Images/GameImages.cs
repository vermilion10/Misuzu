namespace Misuzu.Server.Images;

public sealed class GameImages(string installPath, bool download, ILogger logger)
{
    private static readonly string[] Prefixes = ["img_general_", "img_chr_"];
    private const int Bc7Format = 25;
    private const int MaxSide = 128;
    private const long CacheLimit = 64 * 1024 * 1024;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CheckAfter = TimeSpan.FromSeconds(10);

    private readonly HttpClient _client = new() { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 32 * 1024 * 1024 };
    private readonly SemaphoreSlim _downloads = new(4);
    private readonly SemaphoreSlim _decoding = new(Math.Max(1, Environment.ProcessorCount / 2));
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<(string Name, byte[] Data)>> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Name, byte[] Data)> _recent = new();
    private readonly Dictionary<string, DateTimeOffset> _failed = new(StringComparer.Ordinal);
    private long _cached;
    private AssetCatalog? _catalog;
    private DateTimeOffset _checked;
    private DateTimeOffset _offline;
    private (string Path, DateTime Written) _source;

    public string? Known(string name) => Allowed(name) && Catalog()?.Has(name) == true ? name : null;

    public async Task<byte[]?> Png(string name, CancellationToken cancel = default)
    {
        if (!Allowed(name) || Catalog() is not { } catalog || catalog.Find(name) is not { } entry)
        {
            return null;
        }
        var key = $"{name}/{entry.Hash}";
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var node))
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
                return node.Value.Data;
            }
            if (_failed.TryGetValue(key, out var time) && DateTimeOffset.UtcNow - time < RetryAfter)
            {
                return null;
            }
        }
        try
        {
            var data = catalog.ReadLocal(entry) is { } local && AssetCatalog.Matches(entry, local) ? local : await Download(catalog, entry, cancel);
            if (data is null)
            {
                return null;
            }
            byte[] image;
            await _decoding.WaitAsync(cancel);
            try
            {
                image = await Task.Run(() => Decode(name, data, MaxSide), cancel);
            }
            finally
            {
                _decoding.Release();
            }
            Keep(key, image);
            return image;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning("Image {Name} is not available: {Error}", name, ex.Message);
            lock (_gate)
            {
                _failed[key] = DateTimeOffset.UtcNow;
            }
            return null;
        }
    }

    public static byte[] Decode(string name, byte[] data, int maxSide)
    {
        var texture = UnityTexture.Read(AssetCatalog.Unmask(name, data));
        if (texture.Format != Bc7Format)
        {
            throw new NotSupportedException($"texture format {texture.Format}");
        }
        var (width, height) = (texture.Width, texture.Height);
        var pixels = Bc7.Decode(texture.Data, width, height);
        while (Math.Max(width, height) > maxSide && width % 2 == 0 && height % 2 == 0)
        {
            pixels = Halve(pixels, width, height);
            width /= 2;
            height /= 2;
        }
        return Images.Png.EncodeBottomUp(pixels, width, height);
    }

    private static byte[] Halve(byte[] pixels, int width, int height)
    {
        var output = new byte[pixels.Length / 4];
        var stride = width * 4;
        var to = 0;
        for (var y = 0; y < height; y += 2)
        {
            for (var x = 0; x < width; x += 2, to += 4)
            {
                var from = y * stride + x * 4;
                Span<int> corners = [from, from + 4, from + stride, from + stride + 4];
                int red = 0, green = 0, blue = 0, alpha = 0;
                foreach (var corner in corners)
                {
                    int weight = pixels[corner + 3];
                    red += pixels[corner] * weight;
                    green += pixels[corner + 1] * weight;
                    blue += pixels[corner + 2] * weight;
                    alpha += weight;
                }
                if (alpha > 0)
                {
                    output[to] = (byte)((red + alpha / 2) / alpha);
                    output[to + 1] = (byte)((green + alpha / 2) / alpha);
                    output[to + 2] = (byte)((blue + alpha / 2) / alpha);
                    output[to + 3] = (byte)((alpha + 2) / 4);
                }
            }
        }
        return output;
    }

    private static bool Allowed(string name) => Prefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));

    private async Task<byte[]?> Download(AssetCatalog catalog, AssetCatalog.Entry entry, CancellationToken cancel)
    {
        if (!download || !Uri.TryCreate(catalog.DownloadFormat.Replace("{o}", entry.ObjectName), UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }
        await _downloads.WaitAsync(cancel);
        try
        {
            if (IsOffline())
            {
                return null;
            }
            var data = await _client.GetByteArrayAsync(address, cancel);
            return AssetCatalog.Matches(entry, data) ? data : throw new InvalidDataException("the download does not match its checksum");
        }
        catch (Exception ex) when (!cancel.IsCancellationRequested && ex is TaskCanceledException or HttpRequestException { StatusCode: null })
        {
            lock (_gate)
            {
                _offline = DateTimeOffset.UtcNow;
            }
            logger.LogWarning("The game's asset server did not answer; picture downloads pause for {Seconds} seconds", RetryAfter.TotalSeconds);
            return null;
        }
        finally
        {
            _downloads.Release();
        }
    }

    private bool IsOffline()
    {
        lock (_gate)
        {
            return DateTimeOffset.UtcNow - _offline < RetryAfter;
        }
    }

    private void Keep(string key, byte[] image)
    {
        lock (_gate)
        {
            if (_cache.ContainsKey(key))
            {
                return;
            }
            _cache[key] = _recent.AddFirst((key, image));
            _cached += image.Length;
            while (_cached > CacheLimit && _recent.Last is { } oldest)
            {
                _recent.RemoveLast();
                _cache.Remove(oldest.Value.Name);
                _cached -= oldest.Value.Data.Length;
            }
        }
    }

    private AssetCatalog? Catalog()
    {
        lock (_gate)
        {
            try
            {
                if (DateTimeOffset.UtcNow - _checked < CheckAfter)
                {
                    return _catalog;
                }
                _checked = DateTimeOffset.UtcNow;
                if (AssetCatalog.Newest(installPath) is not { } path)
                {
                    return _catalog;
                }
                var source = (path, File.GetLastWriteTimeUtc(path));
                if (source != _source)
                {
                    _catalog = AssetCatalog.Load(path);
                    _source = source;
                    logger.LogInformation("Game asset list loaded with {Count} entries", _catalog.Count);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogWarning("The game asset list could not be read: {Error}", ex.Message);
            }
            return _catalog;
        }
    }
}
