# nwn2-master-server
NWN2 master server and public server list API, based on Skywing's open-source master server. Polls Neverwinter Nights 2 servers (1.23 and EE).

It listens for server check-ins on UDP 6121, queries every server it knows with the same messages the game's own server browser uses, and serves the result as JSON for websites, forums and bots. Nothing has to be installed on a game server.

One mirror polls; everything else reads the API. Don't run a second public poller against the same servers. Run a [mirror](#mirrors) instead.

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

Either:

- add its `host:port` to [data/known-servers.txt](data/known-servers.txt) with a pull request, or
- run [NWN2ServerMod](https://github.com/NWN2Modding/NWN2ServerMod) with its check-in pointed at this master.

The server has to answer UDP from the internet on its game port, which it already does if players can join.

A server that checks in through NWN2ServerMod is listed as EE, and shows the Discord invite set as `discord` in its NWN2ServerMod config. Every other server is listed as 1.23.

A world that runs several servers can have them listed together: give each the same world name, as `world_name` in its NWN2ServerMod config, or after a `|` on its line in `known-servers.txt` (`play.example.org:5121 | Example World`). The API passes the name on as `world`; a name in the file wins over a reported one.

A server whose outgoing traffic leaves from a different address than players use, as behind a cloud load balancer with separate outbound NAT, sets `listed_address` in its NWN2ServerMod config to the address and port players use.

## Mirrors

A mirror is another copy of this service on someone else's host, so the list survives any one of them going away.

- A mirror with a `Follow` list copies the list from the first of those mirrors that answers, every 30 seconds, and polls nothing.
- If none answers for 2 minutes it polls for itself, and stops when one answers again.
- Mirrors that can't reach each other each poll. That only costs the game servers a few extra packets.

Pages and bots find the mirrors in [data/mirrors.txt](data/mirrors.txt) and try them in order. Add yours with a pull request once it's running.

Servers check in with the mirror that polls. A follower answers check-ins but doesn't act on them until it takes over.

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
  "Follow": []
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

The mirrors to copy the list from, in order, as base URLs (`"https://list.example.org"`). Empty means this mirror always polls. See [Mirrors](#mirrors).

## API

See [docs/API.md](docs/API.md). The message formats are in [docs/PROTOCOL.md](docs/PROTOCOL.md).

## Credit

The protocol handling and listing rules follow Skywing's NWNMasterServer. See [NOTICE](NOTICE).
