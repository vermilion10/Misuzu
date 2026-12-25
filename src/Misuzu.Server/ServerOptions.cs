namespace Misuzu.Server;

public sealed class ServerOptions
{
    public int GrpcPort { get; set; } = 50051;

    public int AuthPort { get; set; } = 50052;

    public string ReplayDirectory { get; set; } = "";

    public string DatabasePath { get; set; } = "data/misuzu.db";

    public string ClientDataPath { get; set; } = "";

    public string ClientInstallPath { get; set; } = "";

    public bool DownloadImages { get; set; } = true;

    public string MasterDirectory { get; set; } = "data/master";

    public string Keyword { get; set; } = Protocol.MessageCodec.ProductionKeyword;

    public string LocalUserId { get; set; } = "misuzu-local-user";

    public bool OwnEverything { get; set; }

    public bool CompressResponses { get; set; }

    public bool ProduceEnabled { get; set; }

    public int? ProduceRandomSeed { get; set; }
}
