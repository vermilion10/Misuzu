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
| `Misuzu.Server` | Local server: answers the client's gRPC calls and the Firebase token exchange, replaying recorded responses for calls it does not implement yet |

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

## Run the local server

The local server replaces both the official API and the Firebase token service, so the client signs in without reaching either.

1. Point the client's API host and both Firebase endpoints at the server:

   ```powershell
   $meta = "<game folder>\<name>_Data\il2cpp_data\Metadata\global-metadata.dat"
   dotnet run --project src/Misuzu.MetadataPatcher -- patch $meta http://127.0.0.1:50051
   dotnet run --project src/Misuzu.MetadataPatcher -- patch $meta "http://127.0.0.1:50052/v1/accounts:signInWithCustomToken?key=" --from "https://identitytoolkit.googleapis.com/v1/accounts:signInWithCustomToken?key="
   dotnet run --project src/Misuzu.MetadataPatcher -- patch $meta "http://127.0.0.1:50052/v1/token?key=" --from "https://securetoken.googleapis.com/v1/token?key="
   ```

2. Start the server:

   ```powershell
   dotnet run --project src/Misuzu.Server
   ```

The server listens on two ports: gRPC over HTTP/2 cleartext on `50051`, and the Firebase-compatible token endpoints over HTTP/1.1 on `50052`. `System.Check`, `Auth.Create` and `Auth.Login` are handled locally and accept any token. Other calls return the most recent successful response recorded by the capture proxy, or an empty response when none was recorded.

| Setting (`Server` section) | Default |
|---|---|
| `GrpcPort` | `50051` |
| `AuthPort` | `50052` |
| `ReplayDirectory` | `../Misuzu.CaptureProxy/captures`, relative to the project folder |
| `CompressResponses` | `false` (the official server never compresses) |

The capture proxy and the server both use port `50051`, so run one at a time. The capture proxy needs only the API host patch; restore the metadata and patch the host alone before capturing again.

## Patcher commands

| Command | Effect |
|---|---|
| `show <metadata>` | Prints the API host and every patched literal, with original and current values |
| `patch <metadata> <value>` | Replaces the API host, or the literal named with `--from`. The new value must not be longer than the original. Indices are looked up in the backup, so patching again is safe. |
| `--from <value>` | Names the original literal to replace instead of detecting the API host by shape |
| `restore <metadata>` | Copies the backup back and forgets all patches |

A client update replaces `global-metadata.dat`. Delete the old `.orig` and `.patch` files, then patch again.
