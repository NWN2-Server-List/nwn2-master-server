# Master server protocol

From Skywing's master (`NWNMasterServer/` in
[SkywingvL/nwn2dev-public](https://github.com/SkywingvL/nwn2dev-public)).

Everything is UDP. Every message starts with a 4-character tag. Numbers are little-endian.

## Messages

| Tag | From → to | Meaning |
|---|---|---|
| `BMST` → `BMSR` | server ↔ master | Check-in, carrying the server's game port (WORD). The master answers `BMSR` + DWORD `0x40` (online). EE servers send it through NWN2ServerMod. |
| `BMRQ` → `BMRP` | master ↔ server | The [report](#reports) NWN2ServerMod sends after a check-in. Not in Skywing's master. |
| `BMHB` `BMSU` `BMMO` `BMDC` | server → master | Heartbeat, startup, module loaded, disconnect. 1.23 only. Not handled. |
| `BMAU` → `BMAR`, `BMPA` → `BMPR` | server ↔ master | CD-key and account checks on player login. 1.23 only. Skywing's master approves all of them. Not handled. |
| `BNXI` → `BNXR` | master ↔ server | Server info. |
| `BNES` → `BNER` | master ↔ server | Server name. |
| `BNDS` → `BNDR` | master ↔ server | Descriptions, game type and links. |

The `BN*` queries are the ones the game's server browser sends, so every NWN2 server answers them,
1.23 or EE.

## Queries

| Query | After the tag |
|---|---|
| `BNXI` | WORD master port |
| `BNES` | WORD master port, BYTE 0 |
| `BNDS` | WORD master port |

The master sends them from a second socket on a random port, and the server replies to that
socket. A server is only listed if it answers an address it never contacted, as it must for
players.

## Replies

**str8** is a string with a 1-byte length, **str32** one with a 4-byte length.

| Reply | After the tag |
|---|---|
| `BNXR` | WORD game port, BYTE `0xFC` (NWN1 sends `0xFD`), then one BYTE each: has password, min level, max level, players, max players, local vault, PvP (0 none, 1 party, 2 full), player pause, one party, ELC, ILR, expansions mask. Then str8 module name, str8 build. |
| `BNER` | BYTE `'U'`, WORD game port, BYTE 0, str8 server name |
| `BNDR` | WORD game port, str32 server description, str32 module description, str32 build, WORD game type, str32 module URL, str32 PWC URL |

- EE and 1.23 both report build `1765`.
- Text is Windows-1252 from most servers and UTF-8 from some. The master reads valid UTF-8 as
  UTF-8 and anything else as Windows-1252.
- Names can contain colour tags such as `<c=#FF0000>`.
- A `BNDR` can be several KB. The master keeps up to 8192 bytes of each of its strings, as UTF-8.

## Listing

1. The master learns of a server from a check-in, from `data/known-servers.txt`, or from another
   mirror's list (`Follow`), which it treats like a check-in: public IPv4 only, as a stated
   address below. Nothing else in that list is kept.
2. It sends `BNXI`. For a check-in it tries both the port in the packet and the port the packet
   came from, for NATs that move the port.
3. The server is listed when it answers. From then on it gets all three queries.

Each public endpoint that answers is eligible for its own listing, even if its reported port matches another server's public port.

An address lists at most 64 servers, so one host can't fill the list. A server that moves port
leaves the old one listed, offline, for a day, so past 64 the address's offline server heard from
longest ago gives way to a new one that answers; with all 64 online, the new one is refused. An
address holds at most 128 check-ins still waiting for an answer; past that a new one takes the
place of its oldest. When the list is full (2000), a new server takes the place of the check-in
that has waited longest. Otherwise a listed server never gives way, and a server in
`data/known-servers.txt` is always added.

A check-in or report from a private or loopback address is a game server on the master's own
network. With `PublicAddress` set it is listed under that address; replies and the token still go
to the address it came from.

## Reports

A report is how the master knows a server is EE, and where the Discord link comes from.
NWN2ServerMod sends one. So does xp_serverlist on a 1.23 server whose ini gives a Discord invite or
a world, and it states edition 1.23.

1. The master answers a check-in with `BMSR`, then `BMRQ` + an 8-byte token, up to 30 a minute
   from one address (see [Timing](#timing)).
2. The server answers from the same socket with `BMRP`: the token, WORD game port, then pairs
   of str8 key and str8 value to the end of the packet.
3. The master keeps the report for the server at that port until the next one, or until the
   server is offline.

A server that only another mirror has a report from (`Follow`) is sent `BMRQ` by this one too,
with its next query, on the game port and with a token for it, every 5 minutes. NWN2ServerMod
answers it from the game socket only with `listed_address` set; otherwise it reports only to the
masters it checks in with, and other mirrors show it as 1.23. xp_serverlist reports only to the
masters it checks in with: nwn2server doesn't answer a `BMRQ` on the game port. A mirror never takes
a report from another.

A check-in's sender can be forged, so a report only counts with the token that was sent back to
its address. A token is good for a minute or two.

| Key | Value |
|---|---|
| `discord` | A Discord invite: the code, or a `discord.gg` or `discord.com/invite` link. Anything else is dropped. |
| `world` | The world the server is part of, for a world that runs several servers. Cut at 64 characters. |
| `address` | Where players reach the server, as `IPv4:port`. See below. Anything else is dropped. |
| `edition` | `1.23`: a 1.23 server, from xp_serverlist. Any other value is dropped. |
| `instance_id` | What names the server among its world's, the same at whatever address and port it runs, for a world whose servers move (a load balancer). 1 to 64 letters, digits, `-`, `_`, `.` or `:`; anything else is dropped. The lists give it as `instance_id`. |

A report without edition `1.23`, one with no keys included, marks the server as EE. Unknown keys
are skipped, so more can be added; a master from before `edition` skips it too, and lists a
reporting 1.23 server as EE.

### A server whose check-ins leave from another address

Behind a load balancer with separate outbound NAT, a server answers players and queries from its
public address, but anything it starts itself, the check-in included, leaves from another one. It
states the public address in its report as `address`.

1. A report that states an address other than its sender's is not kept. The master starts
   querying the stated address and sends `BMRQ` there, on the game port, with a token for it.
   That counts as a check-in from the sender, and as one for the stated address, apart from that
   address's own check-ins: up to 30 a minute each.
2. NWN2ServerMod answers that `BMRQ` from the game socket, so the reply comes from the stated
   address like a query reply does.
3. A report whose sender is the address it states is kept for that address.

So stating an address gets it queried and no more; only the server at that address can be marked
as EE or given a Discord link. A private address is only accepted from a private sender.

## Timing

| What | When |
|---|---|
| Query an online server | every 15 s + a random 0–30 s |
| Offline | 5 minutes after its last reply |
| Retry an offline server in the known list | every 5 minutes |
| Retry any other offline server | hourly, or with the next merge while a mirror in `Follow` hears from it; forgotten a day after its last reply |
| Forget a check-in that never answers | 2 minutes |
| Read the lists of the mirrors in `Follow` | every 30 s; from each, at most 15 new servers asked and 15 offline ones asked again, and at most 16 MB read |
| Ask a server for the report another mirror has (`BMRQ`) | every 5 minutes, with its next query |
| Check-ins from one address | at most 30 a minute; the rest are dropped unanswered until the next |
| Reports stating one address | at most 30 a minute, each also a check-in from its sender |
