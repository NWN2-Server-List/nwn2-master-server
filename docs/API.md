# Server list API

Read-only JSON. Every response comes from the master's last poll; a request never reaches a game
server.

- `Access-Control-Allow-Origin: *`, so any site can call it from the browser.
- `Cache-Control: public, max-age=30`.
- Everything a server reports is untrusted text. Put it in a page as text, never as HTML.

## `GET /api/v1/servers`

The list: online servers first, then by players.

| Query | Default | Meaning |
|---|---|---|
| `online` | `1` | `0` includes offline servers |
| `q` | | Match on name, module, address or world |

```json
{
  "api_version": 1,
  "generated_at": "2026-12-11T23:38:53.6045459+00:00",
  "product": "nwn2",
  "servers": [
    {
      "address": "play.example.org:5121",
      "ip": "203.0.113.10",
      "name": "Example Persistent World",
      "module": "example",
      "server_description": "",
      "module_description": "A persistent roleplaying world set in the Forgotten Realms.",
      "module_url": "https://example.org",
      "pwc_url": "",
      "discord_url": "https://discord.gg/example",
      "edition": "ee",
      "world": "",
      "instance_id": "",
      "online": true,
      "last_seen": "2026-12-11T23:38:45.0902012+00:00",
      "players": { "active": 8, "max": 96 },
      "levels": { "min": 1, "max": 30 },
      "pvp": "full",
      "game_type": 3,
      "game_type_name": "Role Play",
      "build": 1765,
      "expansions_mask": 1,
      "password": false,
      "local_vault": false,
      "one_party": false,
      "player_pause": false,
      "elc": false,
      "ilr": false
    }
  ]
}
```

| Field | Notes |
|---|---|
| `address` | What players connect to: the server's line in `known-servers.txt` if it has one, else `ip:port` |
| `name` | Can contain `<c=...>` colour tags |
| `players.active` | 0 when offline |
| `pvp` | `none`, `party` or `full` |
| `module_url`, `pwc_url` | As the module set them, often without `http://` |
| `edition` | `ee` if the server reports to this mirror through NWN2ServerMod, else `1.23`: a 1.23 server's report, through xp_serverlist, says edition 1.23. An EE server without NWN2ServerMod, with an old one, or that reports only to other mirrors (see the README's Mirrors), shows as `1.23`. |
| `discord_url` | The server's invite as `https://discord.gg/<code>`, or empty. From its report: NWN2ServerMod's on EE, xp_serverlist's on 1.23. |
| `world` | The world the server is part of, or empty. Servers of one world carry the same name, whatever its case; a page can show them together. From the server's line in `known-servers.txt` if that names one, else from its report. |
| `instance_id` | What the server's report names it by (NWN2ServerMod), the same at whatever address and port it runs, or empty. A list can follow one server of a world whose servers move. Empty while the server is offline: a report is kept only while it's online. |
| `game_type_name` | The game's own label for `game_type` (below) |
| `expansions_mask` | Raw bits |
| `online`, `last_seen` | Offline 5 minutes after the last reply |

New fields may be added. `api_version` changes only if an existing one does.

Game types:

| 0 | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 | 11 | 12 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Action | Story | Story lite | Role Play | Team | Melee | Arena | Social | Alternative | PW Action | PW Story | Solo | Tech Support |

## `GET /api/v1/servers/{address}`

One server, the same object, or 404. Takes either `play.example.org:5121` or `203.0.113.10:5121`.

## `GET /api/v1/stats`

```json
{ "servers_online": 20, "players_online": 28, "generated_at": "2026-12-11T23:39:33.109895+00:00" }
```

## `GET /api/v1/history`

Players over time, for a chart. Without a query it is the whole list's.

| Query | Meaning |
|---|---|
| `server` | One server's. Takes either `play.example.org:5121` or `203.0.113.10:5121`. |
| `world` | One world's, its servers added up. The world's name, in any case. |

```json
{
  "api_version": 1,
  "generated_at": "2026-12-28T16:02:10.5512345+00:00",
  "server": "play.example.org:5121",
  "world": "",
  "day": { "start": "2026-12-27T16:05:00+00:00", "step_seconds": 300, "players": [4, 4, 6, 5] },
  "month": { "start": "2026-11-28T17:00:00+00:00", "step_seconds": 3600, "players": [null, null, 12, 9] }
}
```

- `day` has 288 steps of 5 minutes and `month` 720 steps of an hour, oldest first. `start` is when the first step
  began; the last step is the one still running.
- A value is the most players at once in that step. `-1`: offline for the whole step (a world: every server of it).
  `null`: no sample, because the mirror wasn't running or didn't list the server then.
- 404 when nothing is kept for a server or world. The whole list's is never 404, so a page can ask for it once to
  learn whether to offer charts: a mirror from before this has no `/api/v1/history` at all.
- Sampled once a minute from the last poll. Each mirror keeps its own, from the day it started; a mirror never takes
  another's.
- A server's history is kept by the address it is listed at. One in `known-servers.txt` by a host name keeps its
  history when the name moves to a new IP. Any other is kept by `ip:port`, so its history starts again if its IP
  changes. A server gone from the list keeps its history for 30 days, and is found by the address it had.
- A server that reports an `instance_id` has its history kept under that id and its world instead, so it follows
  the server when a load balancer moves it to another address or port. `server` still takes the address it is at
  now. Nothing checks whose an id is: of two servers online with the same one, the one heard from last has the
  history.

## `GET /api/v1/state`

Every server the mirror lists, online or not, in the form it keeps them. For other mirrors, which
read it for servers to ask (`Follow`) and keep nothing else from it; the fields can change between
versions.

## NWNList Scry paths

The paths and shapes NWNList Scry served, so anything written for it only needs the domain
changed. Online servers only; every value is a string.

| Path | Returns |
|---|---|
| `GET /products` | `["NWN2"]` |
| `GET /servers/NWN2` | An array of objects with `server_name`, `server_address`, `online`, `last_heartbeat`, `active_player_count`, `maximum_player_count`, `module_name`, `module_description`, `module_url`, `server_description`, `pwc_url`, `game_type`, `build_number`, `minimum_level`, `maximum_level`, `pvp_level`, `password_protected`, `local_vault`, `player_pause`, `elc_enforced`, and this API's `discord_url`, `edition`, `world` and `instance_id` |
| `GET /count/NWN2` | Players online, as `["28"]` |
