# nwn2-master-server
NWN2 master server and public server list API, based on Skywing's open-source master server. Polls Neverwinter Nights 2 servers (1.23 and EE).

It listens for server check-ins on UDP 6121, queries every server it knows with the same messages the game's own server browser uses, and serves the result as JSON for websites, forums and bots. Nothing has to be installed on a game server.

Mirrors share the polling, one at a time for each server; everything else reads the API. Don't run a second public poller against the same servers. Run a [mirror](#mirrors) instead.

## Requirements
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Windows or Linux

## Building

Open `nwn2-master-server.slnx` in Visual Studio 2026 and build, or:

```
dotnet build
```

## Running

```
dotnet run --project src/Nwn2MasterServer
```

Then open <http://127.0.0.1:5080/api/v1/servers>. It also runs unchanged as a Windows service or a systemd unit.

- UDP `6121` has to be reachable from the internet for check-ins.
- The API listens on localhost only. Put a reverse proxy such as Caddy in front of it for HTTPS.

## Getting a Server Listed

Any of:

- add its `host:port` to [data/known-servers.txt](data/known-servers.txt) with a pull request,
- run [NWN2ServerMod](https://github.com/NWN2Modding/NWN2ServerMod) with its check-in pointed at this master, or
- on a 1.23 server with NWNX4, run [xp_serverlist](plugins/xp_serverlist), which checks in with the masters in [data/masters.txt](data/masters.txt).

The server has to answer UDP from the internet on its game port, which it already does if players can join.

A server that checks in through NWN2ServerMod is listed as EE, and shows the Discord invite set as `discord` in its NWN2ServerMod config. Every other server is listed as 1.23.

A world that runs several servers can have them listed together: give each the same world name, as `world_name` in its NWN2ServerMod config, or after a `|` on its line in `known-servers.txt` (`play.example.org:5121 | Example World`). The API passes the name on as `world`; a name in the file wins over a reported one.

A server whose outgoing traffic leaves from a different address than players use, as behind a cloud load balancer with separate outbound NAT, sets `listed_address` in its NWN2ServerMod config to the address and port players use.

## Mirrors

A mirror is another copy of this service on someone else's host, so the list survives any one of them going away.

- A mirror with a `Follow` list takes in those mirrors' lists every 30 seconds, so a server that checks in with any of them is listed on all.
- Each server keeps the copy of the mirror that heard from it last, and when that was (`last_seen` in `/api/v1/servers`, `last_heartbeat` in the Scry list).
- A server one mirror keeps hearing from is left to that mirror. The others poll it only once it has gone 2 minutes without news, so one mirror going away loses nothing.
- A server no mirror has heard from for a day is dropped by every mirror, and none takes it back from another.
- Mirrors that can't reach each other each poll. That only costs the game servers a few extra packets.

Pages and bots find the mirrors in [data/mirrors.txt](data/mirrors.txt) and try them in order. Add yours with a pull request once it's running.

A server can check in with any mirror.

## Limits and Alerts

So that no one host can flood the list:

- An address holds at most 16 entries: its servers, and check-ins still waiting for an answer. A server in the known list is always added.
- An address may check in 30 times a minute. Past that its check-ins are dropped unanswered until the next minute, so forged ones can't aim the answers at someone else.
- The list holds at most 2000 servers.

When one of these is reached, and for each new server (one taken in from another mirror too), the master logs an alert, and posts it to Discord if [AlertWebhook](#alertwebhook) is set. A server that shouldn't be listed goes in [data/blocked.txt](data/blocked.txt) by pull request; with [ListsUrl](#listsurl) set, every mirror picks it up at its next fetch.

## Configuration

Settings are in `appsettings.json` next to the program. Relative paths are from the program's folder.

```json
"Urls": "http://127.0.0.1:5080",
"Master": {
  "BindAddress": "0.0.0.0",
  "Port": 6121,
  "KnownServersFile": "data/known-servers.txt",
  "BlockedFile": "data/blocked.txt",
  "StateFile": "state/servers.json",
  "PublicAddress": "",
  "Follow": [],
  "ListsUrl": "",
  "AlertWebhook": ""
}
```

### Urls

Where the API listens.

### BindAddress, Port

The UDP address and port for check-ins. Queries go out from the same address on a random port.

### PublicAddress

This host's own public address, as an IP or a name. Only needed when game servers run on the same network as the master: their check-ins then arrive from a private address, and with this set they are listed under the public one. Resolved again every 10 minutes; a name that resolves to a private address is ignored with a warning. Empty by default.

### KnownServersFile

Servers that are always polled, one `host:port` per line, optionally followed by `|` and the world the server is part of. Re-read every 10 minutes, and hostnames are resolved again each time, so an entry follows a server whose IP changes.

### BlockedFile

Servers that are never listed, one `ip` or `ip:port` per line. Re-read every 10 minutes.

### Reading the lists from a URL

Either setting can be an `http` or `https` URL in place of a path. Pointed at the files in this repository, every mirror reads the same lists, and a merged pull request reaches them all within about 15 minutes with no deploy:

```json
"KnownServersFile": "https://raw.githubusercontent.com/NWN2-Server-List/nwn2-master-server/main/data/known-servers.txt",
"BlockedFile": "https://raw.githubusercontent.com/NWN2-Server-List/nwn2-master-server/main/data/blocked.txt"
```

If a list can't be read, the last copy is kept and a warning is logged.

### StateFile

Where listed servers are saved once a minute, so a restart keeps the ones that checked in. Safe to delete.

### Follow

The other mirrors whose lists this one takes in, as base URLs (`"https://list.example.org"`). Empty means this mirror lists only the servers that check in with it and the known ones. See [Mirrors](#mirrors).

### ListsUrl

Where to fetch `known-servers.txt` and `blocked.txt` from instead of the files above, such as this repository's data folder: `https://raw.githubusercontent.com/NWN2-Server-List/nwn2-master-server/main/data/`. Fetched every 10 minutes, so a merged pull request reaches every mirror without a new build. While it can't be reached the last copy is kept; until the first, the files above are used. Empty by default.

### AlertWebhook

A Discord webhook URL that [alerts](#limits-and-alerts) are posted to, gathered every 10 seconds. Server names are shown as code, and no one is pinged. Anyone with the URL can post to the channel, so set it outside the files you share, such as in the environment variable `Master__AlertWebhook`. Empty by default: alerts are only logged. Each mirror alerts for every server new to its own list, so with several mirrors of your own, set it on one of them.

## API

See [docs/API.md](docs/API.md). The message formats are in [docs/PROTOCOL.md](docs/PROTOCOL.md).

## Credit

The protocol handling and listing rules follow Skywing's NWNMasterServer. See [NOTICE](NOTICE).
