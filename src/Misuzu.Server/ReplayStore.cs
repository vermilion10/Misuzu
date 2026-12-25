using System.Text.Json.Nodes;
using Google.Protobuf;
using Misuzu.Protocol;

namespace Misuzu.Server;

public sealed class ReplayStore
{
    private readonly Dictionary<string, IMessage> _responses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(IMessage Request, IMessage Response)>> _exchanges = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<IMessage>> _history = new(StringComparer.Ordinal);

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
                var response = catalog.ParseJson(method.OutputType, body.ToJsonString());
                _responses[path!] = response;
                if (!_history.TryGetValue(path!, out var history))
                {
                    _history[path!] = history = [];
                }
                history.Add(response);
                var requests = root?["request"]?["messages"] as JsonArray;
                var requestBody = requests is { Count: > 0 } ? requests[0]?["body"] : null;
                if (requestBody is not null)
                {
                    var request = catalog.ParseJson(method.InputType, requestBody.ToJsonString());
                    if (!_exchanges.TryGetValue(path!, out var exchanges))
                    {
                        _exchanges[path!] = exchanges = [];
                    }
                    exchanges.RemoveAll(e => e.Request.Equals(request));
                    exchanges.Add((request, response));
                }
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

    public IEnumerable<IMessage> All(string path)
    {
        var responses = _exchanges.TryGetValue(path, out var exchanges) ? exchanges.Select(e => e.Response).ToList() : [];
        if (Find(path) is { } latest && !responses.Contains(latest))
        {
            responses.Add(latest);
        }
        return responses;
    }

    public IReadOnlyList<(IMessage Request, IMessage Response)> Exchanges(string path)
    {
        return _exchanges.TryGetValue(path, out var exchanges) ? exchanges : [];
    }

    public IEnumerable<IMessage> Responses() => _history.Values.SelectMany(h => h);

    public IReadOnlyList<IMessage> Every(string path)
    {
        return _history.TryGetValue(path, out var history) ? history : [];
    }

    public IMessage? FindExact(string path, IMessage request)
    {
        return _exchanges.TryGetValue(path, out var exchanges)
            ? exchanges.FirstOrDefault(e => e.Request.Equals(request)).Response
            : null;
    }

    public IMessage? Find(string path, IMessage request)
    {
        return FindExact(path, request) ?? Find(path);
    }
}
