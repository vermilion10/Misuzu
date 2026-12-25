using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Misuzu.Server.State;

public sealed partial class PhotoStorage(string root, ILogger<PhotoStorage> logger)
{
    public const string Prefix = "/v0/b/";
    private const string OfficialHost = "https://firebasestorage.googleapis.com";
    private const long MaxUploadBytes = 256 * 1024 * 1024;
    private static readonly HttpClient Official = new() { Timeout = TimeSpan.FromSeconds(20) };

    public string Root { get; } = Path.GetFullPath(root);

    public static string MemoryPath(string publicUserId, string id) => $"album/{publicUserId}/{id}.jpg";

    public bool Exists(string name) => File.Exists(FileFor(name));

    public void Copy(string from, string to)
    {
        var source = FileFor(from);
        if (!File.Exists(source))
        {
            return;
        }
        var target = FileFor(to);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target, overwrite: true);
        var sourceThumb = FileFor(Thumbnail(from));
        if (File.Exists(sourceThumb))
        {
            File.Copy(sourceThumb, FileFor(Thumbnail(to)), overwrite: true);
        }
    }

    public async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        var (bucket, name) = Parse(request);
        if (name is null || !SafeName().IsMatch(name) || name.Contains("..", StringComparison.Ordinal))
        {
            logger.LogWarning("Storage request with an unusable object name: {Method} {Path}", request.Method, request.Path);
            await Error(context, StatusCodes.Status400BadRequest, "Invalid object name");
            return;
        }

        var file = FileFor(name);
        var hasBody = request.ContentLength is > 0 || request.Headers.TransferEncoding.Count > 0;
        if ((HttpMethods.IsPost(request.Method) || HttpMethods.IsPut(request.Method)) && hasBody)
        {
            if (request.ContentLength > MaxUploadBytes)
            {
                await Error(context, StatusCodes.Status413PayloadTooLarge, "Upload too large");
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await using (var output = File.Create(file))
            {
                await request.Body.CopyToAsync(output, context.RequestAborted);
            }
            logger.LogInformation("Storage upload {Name} ({Bytes} bytes)", name, new FileInfo(file).Length);
            await context.Response.WriteAsJsonAsync(Metadata(bucket, name, file, request.ContentType), context.RequestAborted);
            return;
        }

        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        {
            if (!File.Exists(file) && !await FetchOfficial(request, file, context.RequestAborted))
            {
                logger.LogInformation("Storage miss {Name}", name);
                await Error(context, StatusCodes.Status404NotFound, "Not Found.");
                return;
            }
            if (request.Query["alt"] == "media")
            {
                context.Response.ContentType = ContentType(name);
                context.Response.ContentLength = new FileInfo(file).Length;
                if (HttpMethods.IsGet(request.Method))
                {
                    await context.Response.SendFileAsync(file, context.RequestAborted);
                }
                return;
            }
            await context.Response.WriteAsJsonAsync(Metadata(bucket, name, file, null), context.RequestAborted);
            return;
        }

        logger.LogWarning("Unhandled storage request {Method} {Name}", request.Method, name);
        await Error(context, StatusCodes.Status405MethodNotAllowed, "Method not allowed");
    }

    private async Task<bool> FetchOfficial(HttpRequest request, string file, CancellationToken ct)
    {
        try
        {
            using var response = await Official.GetAsync(OfficialHost + request.Path + request.QueryString, ct);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.Ordinal) != true)
            {
                return false;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await using var output = File.Create(file);
            await response.Content.CopyToAsync(output, ct);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogInformation("Official storage fetch failed: {Message}", ex.Message);
            return false;
        }
    }

    private static (string Bucket, string? Name) Parse(HttpRequest request)
    {
        var rest = (request.Path.Value ?? "")[Prefix.Length..];
        var slash = rest.IndexOf('/');
        if (slash < 0)
        {
            return (rest, null);
        }
        var bucket = rest[..slash];
        var tail = rest[(slash + 1)..];
        if (tail == "o" || tail == "o/")
        {
            var queryName = request.Query["name"].ToString();
            return (bucket, queryName.Length > 0 ? queryName : null);
        }
        return tail.StartsWith("o/", StringComparison.Ordinal) ? (bucket, Uri.UnescapeDataString(tail[2..])) : (bucket, null);
    }

    private string FileFor(string name) => Path.Combine(Root, name.Replace('/', Path.DirectorySeparatorChar));

    private static string Thumbnail(string name) => name.EndsWith(".jpg", StringComparison.Ordinal) ? name[..^4] + "_t.jpg" : name + "_t";

    private static string ContentType(string name) => name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ? "video/mp4" : "image/jpeg";

    private static Dictionary<string, string> Metadata(string bucket, string name, string file, string? contentType)
    {
        var info = new FileInfo(file);
        var bytes = File.ReadAllBytes(file);
        var time = info.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var generation = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds().ToString() + "000";
        return new Dictionary<string, string>
        {
            ["name"] = name,
            ["bucket"] = bucket,
            ["generation"] = generation,
            ["metageneration"] = "1",
            ["contentType"] = string.IsNullOrEmpty(contentType) ? ContentType(name) : contentType,
            ["timeCreated"] = time,
            ["updated"] = time,
            ["storageClass"] = "STANDARD",
            ["size"] = info.Length.ToString(),
            ["md5Hash"] = Convert.ToBase64String(MD5.HashData(bytes)),
            ["contentEncoding"] = "identity",
            ["contentDisposition"] = $"inline; filename*=utf-8''{Uri.EscapeDataString(Path.GetFileName(name))}",
            ["crc32c"] = "",
            ["etag"] = Convert.ToBase64String(MD5.HashData(bytes))[..12],
            ["downloadTokens"] = new Guid(MD5.HashData(System.Text.Encoding.UTF8.GetBytes(name))).ToString(),
        };
    }

    private static async Task Error(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new { error = new { code = status, message } }, context.RequestAborted);
    }

    [GeneratedRegex(@"^[A-Za-z0-9_\-./]+$")]
    private static partial Regex SafeName();
}
