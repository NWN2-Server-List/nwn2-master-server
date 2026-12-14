# xp_serverlist

An NWNX4 plugin for a 1.23 server (nwn2server.exe with NWNX4). About once a minute it checks the server in with the
masters in `data/masters.txt`, so they list it. Skywing's master is not in that list: xp_bugfix checks in with it already.

## Install

1. Copy `xp_serverlist.dll` from this folder (or your own build, see Build) into NWNX4's `plugins` folder.
2. Add `xp_serverlist` to `plugin_list` in the server's `nwnx.ini`.
3. Restart the server. `xp_serverlist.txt`, next to `nwnx.ini`, says which masters answer.

Nothing has to be set. The game port comes from the server's `-port` (5121 without one), and the masters from
`data/masters.txt` in this repository, read at start and hourly, so a new master needs no new dll. Each time that list
changes, the plugin writes it into the `Masters` line of `xp_serverlist.ini` next to `nwnx.ini` (and makes the file if
there is none), so a start while GitHub can't be reached still checks in with it; while GitHub can't be read, the last
list is kept. To use masters of your own instead, set `MastersUrl =` (empty) and your `Masters` line: see the example here.

The masters' lists can show your Discord invite and your world, as they do for an EE server's NWN2ServerMod settings:
set `Discord` (the code, or a discord.gg or discord.com/invite link) and `World` (the same on each of the world's servers)
in `xp_serverlist.ini`. Set them once the masters run nwn2-master-server with edition 1.23 (docs/PROTOCOL.md, Reports):
an older master lists a server that reports as EE. A world given in `data/known-servers.txt` wins over this one, so set
a world in one place.

## What it sends

Every 60 s, "BMST" and the game port (a WORD, little-endian) to each master's UDP 6121, from a socket of its own. A master
answers "BMSR", and lists the server once the server answers the master's own BNXI on the game port (docs/PROTOCOL.md).

A master also sends "BMRQ" and an 8-byte token. With `Discord` or `World` set, the plugin answers it from the same socket
with "BMRP": the token, the game port, then key and value str8s, `edition` `1.23` first, then `discord` and `world`. It
answers only a master it checked in with that round, once a round. With neither set the BMRQ is not answered, as in 1.0,
and the server is listed as 1.23 with no link.

## The log

`xp_serverlist.txt` has the game port and where the masters come from at start (and the report, when `Discord` or `World`
is set), the masters when the list changes (and when they are written to the ini), and a line for a master when its state
changes: `answers`, `answers, report sent`, `no answer` or `name not found`. So it stays a few lines.

## Build

Visual Studio with C++: open `xp_serverlist.sln` and build Release, x86, or run
`msbuild xp_serverlist.sln -p:Configuration=Release -p:Platform=x86`. The dll and `xp_serverlist_tests.exe` land in
`build\`; the tests print `passed: 0 failure(s)`. The dll is 32-bit, as nwn2server and NWNX4 are, with the C runtime built
in, so a server needs no Visual C++ redistributable. NWNX4 calls it through its plugin interface (the virtual functions at
the top of `xp_serverlist.cpp`); no NWNX4 code is copied here. The `xp_serverlist.dll` in this folder is that build; a
change to the source comes with a new one.

`fake_master.py` is a stand-in master on 127.0.0.1:6121 for trying a build on a test server: point the plugin at it with
`Masters = 127.0.0.1` and `MastersUrl =` in `xp_serverlist.ini`, so no real master gets test check-ins.

## Tested

2026-12-13, NWNX4 1.3.1 and nwn2server 1.23.1765 on a local test server, against `fake_master.py`: NWNX4 registered the
plugin (class SERVERLIST); each check-in was 6 bytes with the server's port 5121, once a minute from one socket; the
stand-in's BMSR was logged as `answers`; the server answered a BNXI on 5121 with a BNXR. Not tested: a real master, and
`data/masters.txt` read from GitHub (the file was not there yet).

1.1, 2026-12-13, on 127.0.0.1 only: the dll loaded as NWNX4 loads it (GetPluginPointerV2, then Init) by a stand-in
program, its ini naming only a local nwn2-master-server and `MastersUrl =`, with a stand-in game server answering the
master's queries on the ini's `Port`. With `Discord` and `World` set, the master listed the server as 1.23 with the link
and the world, and the log said `answers, report sent`; with neither, as 1.23 without them, and no report was sent. The
master from before edition 1.23 listed the same report as EE. Not run inside NWNX4 on a game server: 1.1 changes no
NWNX4 call, only what the plugin's own socket answers.
