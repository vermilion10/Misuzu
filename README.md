# Misuzu

Server-side tooling for a certain anime game's PC client: protocol definitions, the message codec, and a capture proxy for recording API traffic.

## Requirements

- .NET SDK 10.0
- The PC client installed locally

## Projects

| Project | Description |
|---|---|
| `Misuzu.Protocol` | C# message types generated from `proto/` (744 files, 412 RPCs), the payload codec (AES-128-CBC, optional GZip, per-message header), gRPC framing helpers, and a lookup from RPC path to message types |
| `Misuzu.MetadataPatcher` | Points the client at another API host by rewriting the host string in `global-metadata.dat` |
| `Misuzu.CaptureProxy` | Accepts the client's HTTP/2 cleartext connection, forwards each call to the official API over TLS, and writes every call as decoded JSON |

## Build

```powershell
dotnet build src/Misuzu.sln
```

## Capture traffic

1. Point the client at the proxy. The first run saves a backup next to the file as `global-metadata.dat.orig`.

   ```powershell
   dotnet run --project src/Misuzu.MetadataPatcher -- patch "<game folder>\<name>_Data\il2cpp_data\Metadata\global-metadata.dat" http://127.0.0.1:50051
   ```

2. Create `src/Misuzu.CaptureProxy/appsettings.Local.json` with the official API URL. The file is excluded from the repository.

   ```json
   { "Proxy": { "Upstream": "https://<official API host>" } }
   ```

3. Start the proxy:

   ```powershell
   dotnet run --project src/Misuzu.CaptureProxy
   ```

4. Start the client. Each call is written to `captures/` as `<time>-<seq>-<Service>.<Method>.json`, with headers, trailers and the decoded request and response bodies.

Proxy settings are in `src/Misuzu.CaptureProxy/appsettings.json` under `Proxy` and can be overridden on the command line, for example `--Proxy:ListenPort=50052`.

| Setting | Default |
|---|---|
| `ListenPort` | `50051` |
| `Upstream` | None; set it in `appsettings.Local.json` |
| `CaptureDirectory` | `captures` |
| `Keyword` | Production payload keyword |

Capture files contain session credentials and account identifiers. `captures/` is excluded from the repository.

## Patcher commands

| Command | Effect |
|---|---|
| `show <metadata>` | Prints the current API host and whether a backup exists |
| `patch <metadata> <url>` | Replaces the host. The new URL must not be longer than the original (37 bytes). |
| `--from <url>` | Optional on `show` and `patch`: names the original host instead of detecting it by shape |
| `restore <metadata>` | Copies the backup back |

A client update replaces `global-metadata.dat`. Delete the old `.orig` and `.patch` files, then patch again.
