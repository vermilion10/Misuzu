namespace Misuzu.CaptureProxy;

public sealed class ProxyOptions
{
    public int ListenPort { get; set; } = 50051;

    public string Upstream { get; set; } = "";

    public string CaptureDirectory { get; set; } = "captures";

    public string Keyword { get; set; } = Misuzu.Protocol.MessageCodec.ProductionKeyword;
}
