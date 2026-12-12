# Master server protocol

From Skywing's master (`NWNMasterServer/` in
[SkywingvL/nwn2dev-public](https://github.com/SkywingvL/nwn2dev-public)).

Everything is UDP. Every message starts with a 4-character tag. Numbers are little-endian.

## Messages

| Tag | From → to | Meaning |
|---|---|---|
| `BMST` → `BMSR` | server ↔ master | Check-in, carrying the server's game port (WORD). The master answers `BMSR` + DWORD `0x40` (online). EE servers send it through NWN2ServerMod. |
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
- A `BNDR` can be several KB.

## Listing

1. The master learns of a server from a check-in or from `data/known-servers.txt`.
2. It sends `BNXI`. For a check-in it tries both the port in the packet and the port the packet
   came from, for NATs that move the port.
3. The server is listed when it answers. From then on it gets all three queries.

A server that answers at both ports is kept at the one it reports.

## Timing

| What | When |
|---|---|
| Query an online server | every 15 s + a random 0–30 s |
| Offline | 5 minutes after its last reply |
| Retry an offline server in the known list | every 5 minutes |
| Retry any other offline server | hourly; forgotten after 7 days |
| Forget a check-in that never answers | 2 minutes |
