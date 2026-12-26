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
| `Misuzu.Server` | Local server: answers the client's gRPC calls and the Firebase token exchange, keeps account state in SQLite, and replays recorded responses for calls it does not implement yet |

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
| `DatabasePath` | `data/misuzu.db`, relative to the project folder |
| `LocalUserId` | `misuzu-local-user` |
| `ClientDataPath` | Empty. The client's persistent data folder, which holds its downloaded master data. Set it in `appsettings.Local.json`. |
| `ClientInstallPath` | Empty. The folder the client is installed in, used for the pictures on the admin page. Set it in `appsettings.Local.json`. |
| `DownloadImages` | `true`. Gets pictures the client has not downloaded yet from the game's asset server. |
| `MasterDirectory` | `data/master`, relative to the project folder |
| `CompressResponses` | `false` (the official server compresses only very large responses) |

The capture proxy and the server both use port `50051`, so run one at a time, and switch the client's mode to match.

### Master data

The game's master data (cards, lessons, events, levels and the rest of its fixed tables) ships as 309 SQLCipher databases. The client downloads them using the list in `Master.Get` and keeps them in its data folder. On start, the server reads that list from the recorded `Master.Get`, finds each table in the client's cache under `ClientDataPath`, decrypts it with the table's key from the list, and stores a plain SQLite copy under `MasterDirectory`, in a folder named after the master version. Each table holds one `client.master` protobuf message per row, keyed by the fields the schema marks as primary keys.

The server uses master data for values the official server calculates, such as the producer level shown on the profile and business cards.

### Account state

The server keeps one local account in a SQLite database at `DatabasePath`. On first start it creates the account from the most recent recorded `User.Get` response, so the client sees the same account that was captured. `User.Get` is then answered from the database.

Each user table is stored row by row, keyed by the primary-key fields the game's own schema declares. Calls the server implements change rows inside one transaction and return the changed rows in `commonResponse`, as the official server does: full rows under `updatedData`, key fields only under `deletedData`. A rejected call changes nothing and answers with the game's error headers (`x-error-code`, `x-error-action`, `x-error-message-bin`).

Calls that change the account:

| Service | Calls |
|---|---|
| `Profile` | `UpdateName`, `UpdateComment`, `UpdateBirthday`, `UpdateSupportCard`, `UpdateMemory`, `UpdateBadge` |
| `Meishi` | `Update`, `Set`, `Delete` |
| `Home` | `SetCharacters` |
| `Costume` | `Set` |
| `Memory` | `UpdateProtection`, `UpdateTagSetting`, `Inherit`, `FixInherit` |
| `Tutorial` | `Progress` |
| `Story` | `Read`, `ReadProduceStory` |
| `Produce` | `UpdateMemoryDeck`, `UpdateSupportCardDeck` |

Business card designs are not part of the user tables, so the server keeps them alongside the account. On first start it copies the designs of existing cards from the most recent recorded `Meishi.List`. `Meishi.List`, `Meishi.Get`, `Meishi.GetDetail` and `Profile.Get` for the local player are built from the stored account; the name, comment, rank, fan count and images on each card are filled in when the card is sent.

Calls without a handler are answered from the recordings. When several recordings of the same call exist, the one whose request matches is used, otherwise the most recent. Replayed responses still carry the `commonResponse` recorded from the official server. The client applies those rows for the session, but they are not saved to the database.

To start over from the recorded account, stop the server and delete the database file.

### Event mode and TOPS

The High Score Rush event stays open permanently and accepts every idol. Its reward cards and P-items follow the idol's own style, chosen from the newest ultimate cards of that style. The event screen, score rewards, coins and event shop work from the stored account.

TOPS runs on the server from start to result, including lessons, presents, setup shops, auditions, records and the leaderboard. Leaderboard entries come from the recordings; a player whose history was not recorded shows only basic information.

### Contest

Contest runs on the server from season start to season result, including rivals, matches, rehearsals, the ranking, history replays and rewards. Ranked players come from the recorded rankings with their recorded teams. Rivals use the same players, with teams mixed at random from recorded idols to match the strength of your own team. Seasons follow the official dates and grades carry over between them. The admin page can set the contest grade and give back the daily plays.

### Friends and rankings

Friends, followers, the card folder and blocks are stored on the server and start from the recorded lists. Other players come from the recordings, so nobody new follows back. Season rankings show the recorded boards together with your own best results. The Producer Ranking keeps your own best produce and Idol Road points for every idol.

### Circles

Circles work from the stored account: finding, joining and leaving a circle, founding and leading your own, leader messages, reactions and item donations. You start in the recorded circle with its recorded members. Other circles are filled with players from the recordings, and circles that need approval answer within 45 minutes. Members ask for items and donate to your requests over time. In a circle you lead, new players join or apply every 30 minutes. The official waiting times apply; the admin page can clear them.

### Rankings, replays and trails

Idol Road rankings show your best scores by idol, floor and season, with your deck, next to recorded players where a recording exists. Auditions can be replayed from the produce history of runs played on this server. Trails follow your produce runs and work hours and give their jewels and costumes.

### Shop

Packs, costumes and free items can be bought with the jewels on the account, with the official sale dates, purchase limits and resets. Costumes need paid jewels. Items sold for real money, such as jewel packs and the premium mission pass, are always refused and never open a payment window. Jewels and the current premium pass can be set on the admin page instead.

### Gacha

Banners use the official rates wherever they were recorded. Pickup, Select Pickup and Platinum banners take jewels or tickets, count exchange points, and offer their exchange lists. In Select Pickup the chosen idol can be changed at any time and the rates page follows the choice. Banners that ended stay open after the current ones, with their points. Ticket banners without recorded rates give their listed SSR cards with equal chances.

### Endless gacha

The endless gacha runs on the server with the recorded rates. Each coin starts with 10 pulls, then adds rounds of 3, 5, 7 or 10 pulls until it ends. Every run gives at least two SSR cards, and the pull after 30 without an SSR is always one. A run that was interrupted can be continued later, and the banner keeps your longest run. The chance of another round and the size of each round are not published, so the server uses estimates that average about 55 pulls. Coins come from the campaign coin gacha box or the admin page.

### Admin page pictures

The admin page shows the pictures of items, idol cards, support cards, skill cards and P-items. With `ClientInstallPath` set, the server reads them directly from the client's downloaded files when the page asks for them. Pictures the client doesn't have yet come from the game's asset server, unless `DownloadImages` is `false`. They are kept in memory only, so nothing is extracted or written to disk. Without `ClientInstallPath`, the page works as before with names only.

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
