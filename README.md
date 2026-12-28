# nwn2-master-server
NWN2 master server and public server list API, based on Skywing's open-source master server. Polls Neverwinter Nights 2 servers (1.23 and EE).

It listens for server check-ins on UDP 6121, queries every server it knows with the same messages the game's own server browser uses, and serves the result as JSON for websites, forums and bots. Nothing has to be installed on a game server.

Each mirror polls the servers it lists; everything else reads the API. Don't run a second public poller against the same servers. Run a [mirror](#mirrors) instead.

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

## Tests

```
dotnet run --project tests/Nwn2MasterServer.Tests
```

It prints each failure, then `passed: 0 failure(s)`, and returns how many there were. The network tests use UDP and HTTP on 127.0.0.1 only, with test masters on UDP 46121 to 46123.

## Getting a Server Listed

Any of:

- add its `host:port` to [data/known-servers.txt](data/known-servers.txt) with a pull request,
- run [NWN2ServerMod](https://github.com/NWN2Modding/NWN2ServerMod) with its check-in pointed at this master, or
- on a 1.23 server with NWNX4, run [xp_serverlist](plugins/xp_serverlist), which checks in with the masters in [data/masters.txt](data/masters.txt).

The server has to answer UDP from the internet on its game port, which it already does if players can join.

A server that checks in through NWN2ServerMod is listed as EE, and shows the Discord invite set as `discord` in its NWN2ServerMod config, on each master it checks in with (its `master_servers`). A 1.23 server with xp_serverlist shows the invite set as `Discord` in its `xp_serverlist.ini` on each master it checks in with, and stays 1.23: its report says so. Every other server is listed as 1.23. See [Mirrors](#mirrors) for how the other mirrors show it.

A world that runs several servers can have them listed together: give each the same world name, as `world_name` in its NWN2ServerMod config, `World` in its `xp_serverlist.ini`, or after a `|` on its line in `known-servers.txt` (`play.example.org:5121 | Example World`). The API passes the name on as `world`; a name in the file wins over a reported one, so give a world's servers their name in one place, spelled the same on each. Each mirror takes a server's address and world from its own known list, so mirrors show the same when they read the same list ([ListsUrl](#listsurl)).

A server whose outgoing traffic leaves from a different address than players use, as behind a cloud load balancer with separate outbound NAT, sets `listed_address` in its NWN2ServerMod config to the address and port players use.

## Mirrors

A mirror is another copy of this service on someone else's host, so the list survives any one of them going away.

- A mirror with a `Follow` list reads those mirrors' lists every 30 seconds for servers it doesn't have, and asks each one itself, as if it had checked in. It lists a server once the server answers it, so a server that checks in with any mirror is listed on all.
- Nothing another mirror says about a server is kept, so a mirror can't pass on made-up servers or change a real one. Each mirror shows what the server told it, `last_seen` in `/api/v1/servers` (`last_heartbeat` in the Scry list) included.
- So an EE server shows as EE, with its Discord link and the world it reports, only on the mirrors it reports to: the ones NWN2ServerMod checks in with, and, with `listed_address` set, every mirror, as one that hears of it from another asks it for its own report every 5 minutes. On the rest it shows as 1.23, with the world from that mirror's known list if it names one. A 1.23 server with xp_serverlist reports to the masters in `data/masters.txt`, as it checks in with each; elsewhere it shows without its link or reported world.
- At most 15 new servers from one mirror's list are asked each time, as many a minute as one address may check in, and as many again that this mirror has as offline. At most 16 MB of the list is read.
- A mirror's list names public IPv4 addresses only, as a report states one: a private address counts only from a mirror whose URL is on a private network or this machine.
- Every mirror polls every server it lists, so one mirror going away loses nothing. That costs a game server three small queries every 15 to 45 seconds for each mirror, the queries a player's server browser sends.
- A server not heard from for a day is dropped.

Pages and bots find the mirrors in [data/mirrors.txt](data/mirrors.txt) and try them in order. Add yours with a pull request once it's running.

A server can check in with any mirror.

## Limits and Alerts

So that no one host can flood the list:

- An address lists at most 64 servers. Past that, its offline server heard from longest ago gives way to a new one that answers, since a server that moves port leaves the old one listed for a day; with all 64 online, more are refused. A server in the known list is always added.
- An address holds at most 128 check-ins still waiting for an answer; past that a new one takes the place of its oldest.
- An address may check in 30 times a minute. Past that its check-ins are dropped unanswered until the next minute, so forged ones can't aim the answers at someone else. A report that states another address counts as a check-in for its sender, and for the address it states, apart from that address's own check-ins.
- The list holds at most 2000 servers. When it's full, a new server takes the place of the check-in that has waited longest; a listed server never gives way.
- Each description and link a server sends is kept to 8192 bytes.

The master logs an alert when the list or an address is full, when an address goes over 30 a minute, when a mirror's list has more than 100 servers new here, and for each new server, and posts it to Discord if [AlertWebhook](#alertwebhook) is set. A server that shouldn't be listed goes in [data/blocked.txt](data/blocked.txt) by pull request; with [ListsUrl](#listsurl) set, every mirror picks it up at its next fetch.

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
  "HistoryFile": "state/history.json",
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

Servers that are never listed, one `ip`, `ip:port` or range such as `192.0.2.0/24` per line. Re-read every 10 minutes.

### StateFile

Where listed servers are saved once a minute, so a restart keeps the ones that checked in. Safe to delete.

### HistoryFile

Where players over time are saved every 5 minutes, for the charts a page draws from [`/api/v1/history`](docs/API.md): about 3 KB a server, world and the list as a whole, for 30 days. Safe to delete; the charts then start again. A settings file without this key uses `state/history.json`.

### Follow

The other mirrors whose lists this one reads for servers to ask, as base URLs (`"https://list.example.org"`). Empty means this mirror lists only the servers that check in with it and the known ones. See [Mirrors](#mirrors).

### ListsUrl

Where to fetch `known-servers.txt` and `blocked.txt` from instead of the files above, such as this repository's data folder: `https://raw.githubusercontent.com/NWN2-Server-List/nwn2-master-server/main/data/`. Fetched every 10 minutes, so a merged pull request reaches every mirror without a new build. While it can't be reached the last copy is kept; until the first, the files above are used. Empty by default.

### AlertWebhook

A Discord webhook URL that [alerts](#limits-and-alerts) are posted to, gathered every 10 seconds. Server names are shown as code, and no one is pinged. Anyone with the URL can post to the channel, so set it outside the files you share, such as in the environment variable `Master__AlertWebhook`. Empty by default: alerts are only logged. Each mirror alerts for every server new to its own list, so with several mirrors of your own, set it on one of them.

## API

See [docs/API.md](docs/API.md). The message formats are in [docs/PROTOCOL.md](docs/PROTOCOL.md).

## Discord Bot

[discord-bot](discord-bot) is a bot any server can run: it shows the server's player count as its Discord status, or the total of a world's servers, and answers `/population`. Its README has the setup steps.

## The 1.23 Server Browser

Skywing's Client Extension filled the 1.23 client's in-game server browser from his master, which is gone. [client-extension](client-extension) has a copy that fills it from the mirrors instead; its README has the steps.

The copy reads the list every mirror serves at `/servers/NWN2` (see [docs/API.md](docs/API.md)), over HTTPS, so a mirror needs nothing more to answer it. Players' copies start out with the mirrors at nwn2servers.chrisvall.com, nwn2servers.bgtscc.net, list.sundren.duckdns.org and servers.nwn2legends.com; one that doesn't answer is passed over. The Client Extension's update check and its count of players online go to the first mirror at `/NWNMasterServerAPI/NWNMasterServerAPI.svc/ASMX`, which a mirror answers once it runs a master from 0de7743 on; until then the game logs that those two failed, and the list works all the same.

## Credit

The protocol handling and listing rules follow Skywing's NWNMasterServer. See [NOTICE](NOTICE).
