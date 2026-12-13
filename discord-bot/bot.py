"""Shows how many players are on a Neverwinter Nights 2 server, or on every server of one world,
as a Discord bot's status. The counts come from the server list mirrors in data/mirrors.txt.
Settings are in .env; README.md has the setup steps."""

import asyncio
import csv
import logging
import os
import re
import socket
import struct
import sys
from dataclasses import dataclass, replace
from datetime import datetime, timedelta, timezone

import aiohttp
import discord
from discord import app_commands
from discord.ext import tasks
from dotenv import load_dotenv

load_dotenv()
log = logging.getLogger("nwn2-population-bot")


def _setting(name: str, default: str = "") -> str:
    return os.environ.get(name, default).strip()


def _number(name: str, default: int) -> int:
    try:
        return int(_setting(name) or default)
    except ValueError:
        sys.exit(f"{name} in .env must be a whole number.")


# Which servers to count. The first of these that is set is used.
SERVER_ADDRESSES = [a.strip() for a in _setting("SERVER_ADDRESS").split(",") if a.strip()]
WORLD_NAME = _setting("WORLD_NAME")
MODULE_NAME = _setting("MODULE_NAME")

STATUS_ONLINE = _setting("STATUS_ONLINE", "{players}/{max} players online")
STATUS_OFFLINE = _setting("STATUS_OFFLINE", "server offline")
STATUS_UNAVAILABLE = _setting("STATUS_UNAVAILABLE", "population: unavailable")
COMMAND_NAME = _setting("COMMAND_NAME", "population")
# The command's answer is shown only to the person who asked, unless this is 1.
COMMAND_PUBLIC = _setting("COMMAND_PUBLIC", "0") == "1"
POLL_INTERVAL_SECONDS = _number("POLL_INTERVAL_SECONDS", 60)

MIRRORS_URL = _setting(
    "MIRRORS_URL",
    "https://raw.githubusercontent.com/NWN2-Server-List/nwn2-master-server/main/data/mirrors.txt",
)
MIRRORS_REFRESH_SECONDS = _number("MIRRORS_REFRESH_SECONDS", 3600)
# The last list fetched, so a start while MIRRORS_URL can't be reached still has it.
MIRRORS_CACHE = _setting("MIRRORS_CACHE", os.path.join("logs", "mirrors-cache.txt"))
DIRECT_QUERY = _setting("DIRECT_QUERY", "1") != "0"
HOLD_LAST_GOOD_SECONDS = _number("HOLD_LAST_GOOD_SECONDS", 300)

# The bot posts nothing unless a channel is set here. ALERT_CHANNEL_ID gets a line when a mirror
# fails, the source of the counts changes, or something else goes wrong; POPULATION_CHANNEL_ID
# gets one when players log in or out. POPULATION_CSV is a file to append each change to.
ALERT_CHANNEL_ID = _number("ALERT_CHANNEL_ID", 0)
POPULATION_CHANNEL_ID = _number("POPULATION_CHANNEL_ID", 0)
POPULATION_CSV = _setting("POPULATION_CSV")

HTTP_ERRORS = (aiohttp.ClientError, asyncio.TimeoutError, ValueError, KeyError, TypeError)


@dataclass(frozen=True)
class Server:
    address: str  # as the list shows it: host:port
    endpoint: str  # what the direct query is sent to
    name: str
    module: str
    world: str
    online: bool
    players: int
    maximum: int


@dataclass(frozen=True)
class Reading:
    servers: tuple[Server, ...]

    @property
    def online(self) -> list[Server]:
        return [s for s in self.servers if s.online]

    @property
    def players(self) -> int:
        return sum(s.players for s in self.online)

    @property
    def maximum(self) -> int:
        return sum(s.maximum for s in self.online)


def _now() -> datetime:
    return datetime.now(timezone.utc)


_notes: dict[str, str] = {}
_alerts: list[str] = []  # lines waiting to be posted to ALERT_CHANNEL_ID


def _note(key: str, message: str | None, level: int = logging.WARNING, alert: bool = True) -> None:
    """Logs a message when it changes, so a mirror that stays down is one line, not one a poll.
    With an alert channel set, the line is posted there too."""
    if _notes.get(key) == message:
        return
    if message is None:
        del _notes[key]
        return
    _notes[key] = message
    log.log(level, message)
    if alert and ALERT_CHANNEL_ID:
        _alerts.append(("\N{WARNING SIGN} " if level >= logging.WARNING else "") + message)


def _clean(text: object) -> str:
    """A name a server reports, without the game's colour tags and control characters."""
    text = re.sub(r"</?c[^>]*>", "", str(text))
    return "".join(c for c in text if c.isprintable()).strip()[:100]


def _server(row: object) -> Server | None:
    """One entry of a mirror's /api/v1/servers. Everything in it is untrusted."""
    try:
        address = str(row["address"])
        port = int(address.rsplit(":", 1)[1])
        players = row.get("players") or {}
        return Server(
            address=address,
            endpoint=f"{row.get('ip') or address.rsplit(':', 1)[0]}:{port}",
            name=_clean(row.get("name") or "") or address,
            module=str(row.get("module") or ""),
            world=_clean(row.get("world") or ""),
            online=row.get("online") is True,
            players=int(players.get("active") or 0),
            maximum=int(players.get("max") or 0),
        )
    except (AttributeError, IndexError, KeyError, TypeError, ValueError):
        return None


def select(rows: object, addresses: set[str]) -> list[Server]:
    """The configured servers out of a mirror's list, in address order."""
    servers = [s for s in map(_server, rows if isinstance(rows, list) else []) if s]
    if SERVER_ADDRESSES:
        servers = [s for s in servers if s.address.casefold() in addresses or s.endpoint in addresses]
    elif WORLD_NAME:
        servers = [s for s in servers if s.world.casefold() == WORLD_NAME.casefold()]
    else:
        servers = [s for s in servers if s.module == MODULE_NAME]
    return sorted(servers, key=lambda s: s.address)


def _label() -> str:
    if SERVER_ADDRESSES:
        return ", ".join(SERVER_ADDRESSES)
    return f"world {WORLD_NAME!r}" if WORLD_NAME else f"module {MODULE_NAME!r}"


def _resolve(address: str) -> tuple[str, int] | None:
    """'host:port' -> (ipv4, port)."""
    try:
        host, port = address.rsplit(":", 1)
        return socket.gethostbyname(host), int(port)
    except (ValueError, OSError):
        return None


def _wanted_addresses() -> set[str]:
    """SERVER_ADDRESS as written and as ip:port: a mirror may show either."""
    wanted = {a.casefold() for a in SERVER_ADDRESSES}
    for address in SERVER_ADDRESSES:
        if target := _resolve(address):
            wanted.add(f"{target[0]}:{target[1]}")
    return wanted


def _parse_mirror_lines(text: str) -> list[str]:
    urls = []
    for line in text.splitlines():
        line = line.split("#", 1)[0].strip().rstrip("/")
        if line.startswith(("https://", "http://")):
            urls.append(line)
    return urls


def _load_cached_mirrors() -> list[str]:
    try:
        with open(MIRRORS_CACHE, encoding="utf-8") as handle:
            return _parse_mirror_lines(handle.read())
    except OSError:
        return []


_mirrors: list[str] = _load_cached_mirrors()
_mirrors_due = _now()


async def _refresh_mirrors(session: aiohttp.ClientSession) -> None:
    """Re-reads the mirror list every MIRRORS_REFRESH_SECONDS, or 5 minutes after a failure, and
    keeps the list it has when the new one can't be read."""
    global _mirrors, _mirrors_due
    if _now() < _mirrors_due:
        return
    _mirrors_due = _now() + timedelta(minutes=5)
    try:
        async with session.get(MIRRORS_URL) as resp:
            resp.raise_for_status()
            text = await resp.text()
    except HTTP_ERRORS as exc:
        _note("mirrors", f"Could not read {MIRRORS_URL} ({exc}); keeping {len(_mirrors)} mirrors")
        return
    urls = _parse_mirror_lines(text)
    if not urls:
        _note("mirrors", f"{MIRRORS_URL} lists no mirrors; keeping {len(_mirrors)}")
        return
    _note("mirrors", None)
    _mirrors_due = _now() + timedelta(seconds=MIRRORS_REFRESH_SECONDS)
    if urls != _mirrors:
        log.info("Mirrors: %s", ", ".join(urls))
    _mirrors = urls
    try:
        os.makedirs(os.path.dirname(MIRRORS_CACHE) or ".", exist_ok=True)
        with open(MIRRORS_CACHE, "w", encoding="utf-8") as handle:
            handle.write(text)
    except OSError as exc:
        _note("mirrors-cache", f"Could not write {MIRRORS_CACHE}: {exc}")


def _query(endpoint: str, timeout: float = 3.0) -> tuple[int, int] | None:
    """Asks a game server itself, as the in-game browser does: "BNXI" and the port to answer.
    The "BNXR" reply has the player count at byte 10 and the maximum at byte 11
    (docs/PROTOCOL.md). Every NWN2 server answers it, 1.23 or EE."""
    target = _resolve(endpoint)
    if target is None:
        return None
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
            sock.settimeout(timeout)
            sock.bind(("0.0.0.0", 0))
            sock.sendto(b"BNXI" + struct.pack("<H", sock.getsockname()[1]), target)
            while True:
                data, source = sock.recvfrom(2048)
                if source == target and data[:4] == b"BNXR" and len(data) >= 12:
                    return data[10], data[11]
    except OSError:  # no answer in time, or the address can't be reached
        return None


async def _ask_servers(servers: list[Server]) -> Reading | None:
    """A reading from the game servers themselves, or None if none of them answers."""
    answers = await asyncio.gather(*(asyncio.to_thread(_query, s.endpoint) for s in servers))
    if all(a is None for a in answers):
        return None
    return Reading(tuple(
        replace(s, online=a is not None, players=a[0] if a else 0, maximum=a[1] if a else 0)
        for s, a in zip(servers, answers)
    ))


# The servers as a mirror last listed them: what the direct query asks when no mirror answers.
_members: list[Server] = []
_last_good: tuple[Reading, datetime] | None = None


def _good(reading: Reading, source: str) -> Reading:
    global _last_good
    _note("source", f"Player counts come from {source}", logging.INFO)
    _last_good = (reading, _now())
    return reading


async def fetch() -> Reading | None:
    """Tries, in order:
    1. each mirror, taking the first that lists one of the servers online;
    2. the game servers themselves;
    3. a mirror's word that they are offline;
    4. the last good reading, for HOLD_LAST_GOOD_SECONDS.
    None when all of them fail."""
    global _members
    wanted = await asyncio.to_thread(_wanted_addresses)
    offline = None
    async with aiohttp.ClientSession(timeout=aiohttp.ClientTimeout(total=10)) as session:
        await _refresh_mirrors(session)
        for mirror in list(_mirrors):
            try:
                async with session.get(f"{mirror}/api/v1/servers?online=0") as resp:
                    resp.raise_for_status()
                    rows = (await resp.json(content_type=None))["servers"]
            except HTTP_ERRORS as exc:
                _note(mirror, f"{mirror}: {exc or type(exc).__name__}")
                continue
            members = select(rows, wanted)
            if not members:
                _note(mirror, f"{mirror}: {_label()} is not listed")
                continue
            _note(mirror, None)
            _members = members
            reading = Reading(tuple(members))
            if reading.online:
                # The mirrors after this one aren't asked, so what was said of them is out of date.
                for later in _mirrors[_mirrors.index(mirror) + 1:]:
                    _note(later, None)
                return _good(reading, mirror)
            offline = offline or reading

    servers = _members or [Server(a, a, a, "", "", False, 0, 0) for a in SERVER_ADDRESSES]
    if DIRECT_QUERY and servers:
        if reading := await _ask_servers(servers):
            return _good(reading, "the game server itself")

    if offline:
        _note("source", "The mirrors list it offline", logging.INFO)
        return offline
    if _last_good and _now() - _last_good[1] <= timedelta(seconds=HOLD_LAST_GOOD_SECONDS):
        _note("source", "No source answers; holding the last good reading", logging.INFO)
        return _last_good[0]
    _note("source", "No source answers", logging.WARNING)
    return None


def status_text(reading: Reading | None) -> str:
    if reading is None:
        return STATUS_UNAVAILABLE
    if not reading.online:
        return STATUS_OFFLINE
    return STATUS_ONLINE.format(players=reading.players, max=reading.maximum, servers=len(reading.online))


def _safe(text: str) -> str:
    """Server text for a Discord message: no markdown or mention in it takes effect."""
    return discord.utils.escape_markdown(discord.utils.escape_mentions(text))


def describe(reading: Reading | None) -> str:
    """The reply to the command: the total, and each server of a world on its own line."""
    if reading is None:
        return "The player count is unavailable right now."
    servers = reading.servers
    worlds = {s.world.casefold() for s in servers}
    if len(servers) == 1:
        title = servers[0].name
    elif len(worlds) == 1 and servers[0].world:
        title = servers[0].world
    else:
        title = "All servers"
    if not reading.online:
        return f"**{_safe(title)}** is offline."
    lines = [f"**{_safe(title)}**: {reading.players}/{reading.maximum} players online"]
    if len(servers) > 1:
        # Servers of one name are told apart by their address.
        named = len({s.name for s in servers}) == len(servers)
        lines += [
            _safe(s.name if named else f"{s.name} ({s.address})") + ": "
            + (f"{s.players}/{s.maximum}" if s.online else "offline")
            for s in servers
        ]
    return "\n".join(lines)[:2000]


client = discord.Client(intents=discord.Intents.default(), allowed_mentions=discord.AllowedMentions.none())
tree = app_commands.CommandTree(client)
_reading: Reading | None = None

if COMMAND_NAME:
    @tree.command(name=COMMAND_NAME, description="Players online now")
    async def population(interaction: discord.Interaction):
        await interaction.response.send_message(describe(_reading), ephemeral=not COMMAND_PUBLIC)


async def _send(channel_id: int, text: str) -> None:
    channel = client.get_channel(channel_id) or await client.fetch_channel(channel_id)
    await channel.send(text, suppress_embeds=True)


# The count at the last poll and how many servers it was of, or None after a poll without one.
_last_count: tuple[int, int] | None = None


def _record(players: int, maximum: int, delta: int | None) -> None:
    """Appends a reading to POPULATION_CSV. delta is empty for the first reading after a gap."""
    os.makedirs(os.path.dirname(POPULATION_CSV) or ".", exist_ok=True)
    is_new = not os.path.exists(POPULATION_CSV)
    with open(POPULATION_CSV, "a", newline="", encoding="utf-8") as handle:
        writer = csv.writer(handle)
        if is_new:
            writer.writerow(["timestamp_utc", "active", "maximum", "delta"])
        writer.writerow([_now().isoformat(timespec="seconds"), players, maximum, "" if delta is None else delta])


async def _track(reading: Reading | None) -> None:
    """Posts and records each change of the count."""
    global _last_count
    if not POPULATION_CHANNEL_ID and not POPULATION_CSV:
        return
    if reading is None or not reading.online:
        _last_count = None
        return
    last, _last_count = _last_count, (reading.players, len(reading.online))
    # A gap, or a server of the world going down or coming back, is not a mass logout or login.
    previous = last[0] if last and last[1] == len(reading.online) else None
    delta = None if previous is None else reading.players - previous
    if delta == 0:
        return
    if POPULATION_CSV:
        _record(reading.players, reading.maximum, delta)
    if delta is None or not POPULATION_CHANNEL_ID:
        return
    change = (
        f"\N{LARGE GREEN CIRCLE} **+{delta} logged in**" if delta > 0
        else f"\N{LARGE RED CIRCLE} **{-delta} logged out**"
    )
    await _send(
        POPULATION_CHANNEL_ID,
        f"{change} \N{EM DASH} {reading.players}/{reading.maximum} online (was {previous})",
    )


async def _post_alerts() -> None:
    """Posts the lines gathered since the last poll as one message."""
    if not _alerts:
        return
    text = "\n".join(_alerts)[:2000]
    _alerts.clear()
    await _send(ALERT_CHANNEL_ID, text)


@tasks.loop(seconds=POLL_INTERVAL_SECONDS)
async def update_status():
    global _reading
    try:
        _reading = await fetch()
    except Exception as exc:
        log.exception("Reading the player count failed")
        _note("fetch", f"Reading the player count failed: {exc!r}")
        _reading = None
    else:
        _note("fetch", None)

    # Each on its own, so a bad channel or an unwritable file never stops the status.
    try:
        await _track(_reading)
    except Exception as exc:
        _note("track", f"Could not post or record the change in players: {exc}")
    else:
        _note("track", None)
    try:
        await _post_alerts()
    except Exception as exc:
        _note("alerts", f"Could not post to the alert channel: {exc}", alert=False)
    else:
        _note("alerts", None)

    text = status_text(_reading)
    # A custom status is shown as written; the other kinds get "Watching" or "Playing" in front.
    await client.change_presence(activity=discord.CustomActivity(name=text[:128]))
    _note("status", f"Status: {text}", logging.INFO, alert=False)


@client.event
async def on_ready():
    log.info("Logged in as %s", client.user)
    if update_status.is_running():  # Discord sends this again after a reconnect
        return
    try:
        await tree.sync()
    except discord.HTTPException as exc:
        _note("command", f"Could not register /{COMMAND_NAME}: {exc}")
    update_status.start()


def _check_settings() -> None:
    if not (SERVER_ADDRESSES or WORLD_NAME or MODULE_NAME):
        sys.exit("Set SERVER_ADDRESS, WORLD_NAME or MODULE_NAME in .env.")
    for address in SERVER_ADDRESSES:
        if not re.fullmatch(r"[^\s:]+:\d{1,5}", address):
            sys.exit(f"SERVER_ADDRESS: {address!r} is not host:port.")
    try:
        STATUS_ONLINE.format(players=0, max=0, servers=0)
    except (IndexError, KeyError, ValueError):
        sys.exit("STATUS_ONLINE can use {players}, {max} and {servers} only.")
    if COMMAND_NAME and not re.fullmatch(r"[a-z0-9_-]{1,32}", COMMAND_NAME):
        sys.exit("COMMAND_NAME must be 1 to 32 lowercase letters, digits, - or _.")


async def _check() -> None:
    """python bot.py --check: one reading, printed, without Discord."""
    reading = await fetch()
    print("\nStatus: " + status_text(reading))
    print(f"/{COMMAND_NAME or 'population'} would answer:\n" + describe(reading))


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
    _check_settings()
    if "--check" in sys.argv:
        asyncio.run(_check())
    else:
        token = _setting("DISCORD_BOT_TOKEN")
        if not token:
            sys.exit("Set DISCORD_BOT_TOKEN in .env.")
        client.run(token, log_handler=None)
