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

1. Switch the client to capture mode. The first change saves a backup next to the file as `global-metadata.dat.orig`.

   ```powershell
   dotnet run --project src/Misuzu.MetadataPatcher -- mode "<game folder>\<name>_Data\il2cpp_data\Metadata\global-metadata.dat" capture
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

1. Switch the client to server mode, which points the API host and both Firebase endpoints at the server:

   ```powershell
   dotnet run --project src/Misuzu.MetadataPatcher -- mode "<game folder>\<name>_Data\il2cpp_data\Metadata\global-metadata.dat" server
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

The capture proxy and the server both use port `50051`, so run one at a time, and switch the client's mode to match.

## Patcher commands

Close the client before changing its metadata.

| Command | Effect |
|---|---|
| `mode <metadata> official` | Restores the original file |
| `mode <metadata> capture` | Points the API host at the capture proxy (`http://127.0.0.1:50051`) |
| `mode <metadata> server` | Points the API host and both Firebase endpoints at the local server (`50051` and `50052`) |
| `show <metadata>` | Prints the patched literals with original and current values, and the current mode |
| `patch <metadata> <value> [--from <original>]` | Replaces a single literal: the API host by default, or the literal named with `--from`. A manual patch leaves the mode as `custom`. |
| `restore <metadata>` | Same as `mode official` |

`capture` and `server` accept `--api <url>` and `--auth <url>` to use other ports. Each mode is built from the backup, so switching between modes in any order is safe. New values must not be longer than the literals they replace.

A client update replaces `global-metadata.dat`. Delete the old `.orig` and `.patch` files, then switch modes again.
