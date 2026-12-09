using System.Text.Json.Nodes;
using Google.Protobuf;
using Misuzu.Protocol;

namespace Misuzu.Server;

public sealed class ReplayStore
{
    private readonly Dictionary<string, IMessage> _responses = new(StringComparer.Ordinal);

    public ReplayStore(ProtocolCatalog catalog, string directory, ILogger logger)
    {
        Directory = directory;
        if (!System.IO.Directory.Exists(directory))
        {
            logger.LogWarning("Replay directory {Directory} does not exist; RPCs without a handler return empty responses", directory);
            return;
        }

        foreach (var file in System.IO.Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(file));
                var path = root?["path"]?.GetValue<string>();
                var method = path is null ? null : catalog.FindMethod(path);
                var status = root?["response"]?["trailers"]?["grpc-status"]?.GetValue<string>();
                var messages = root?["response"]?["messages"] as JsonArray;
                var body = messages is { Count: > 0 } ? messages[0]?["body"] : null;
                if (method is null || status != "0" || body is null)
                {
                    continue;
                }
                _responses[path!] = catalog.ParseJson(method.OutputType, body.ToJsonString());
            }
            catch (Exception ex)
            {
                logger.LogWarning("Skipped replay file {File}: {Error}", Path.GetFileName(file), ex.Message);
            }
        }
    }

    public string Directory { get; }

    public int Count => _responses.Count;

    public IMessage? Find(string path)
    {
        return _responses.GetValueOrDefault(path);
    }
}
