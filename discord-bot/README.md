# Discord population bot

A small Discord bot for a Neverwinter Nights 2 PW. It shows the player count as its status:

> 12/96 players online

and answers `/population`, shown only to the person who asked. For a world that runs several
servers, it shows the world's total, and `/population` lists each server:

> **Example World**: 31/192 players online
> Example South: 22/96
> Example North: 9/96

The counts come from this server list, so the game server needs no plugin and no change. It works
for 1.23 and Enhanced Edition servers. The server only has to be on the list: see
[Getting a Server Listed](../README.md#getting-a-server-listed).

The bot posts no messages unless you give it a channel to post in: see [Messages](#messages).

## Setup

You need a computer that stays on (the game server's own machine is fine) with
[Python](https://www.python.org/downloads/) 3.10 or newer.

### 1. Create the bot in Discord

1. Open the [Discord Developer Portal](https://discord.com/developers/applications) and choose
   **New Application**. Its name is the name the bot will have.
2. Open **Bot** in the left menu, choose **Reset Token**, and copy the token. You paste it in
   step 3. Treat it like a password.
3. Open **OAuth2** in the left menu. Under **OAuth2 URL Generator**, tick `bot` and
   `applications.commands`. No permissions are needed.
4. Copy the URL at the bottom, open it in your browser, and pick your Discord server.

The bot now shows in your member list, offline.

### 2. Get the files

1. Download this folder (`bot.py`, `requirements.txt`, `.env.example`) to the computer.
2. Open a terminal in that folder and run:

   ```
   pip install -r requirements.txt
   ```

### 3. Fill in the settings

1. Copy `.env.example` to `.env`.
2. Open `.env` in a text editor and paste the token after `DISCORD_BOT_TOKEN=`.
3. Say which servers to count. Set **one** of these:

   | Your server | Set | Example |
   |---|---|---|
   | One server | `SERVER_ADDRESS` | `SERVER_ADDRESS=play.example.org:5121` |
   | Several servers of one world | `WORLD_NAME` | `WORLD_NAME=Example World` |
   | Several servers, no world name on the list | `SERVER_ADDRESS`, with commas | `SERVER_ADDRESS=play.example.org:5121,play.example.org:5122` |

   Write the address the way players connect to it, with the port.

### 4. Test it

```
python bot.py --check
```

This reads the count once and prints what the bot would show, without connecting to Discord:

```
Status: 12/96 players online
/population would answer:
**Example Server**: 12/96 players online
```

If it says `is not listed`, see [Troubleshooting](#troubleshooting).

### 5. Run it

```
python bot.py
```

The bot comes online in Discord and updates its status every minute. `/population` can take a few
minutes to appear the first time.

To keep it running after you log off or restart the computer:

- **Windows:** open Task Scheduler and choose **Create Task**. Trigger: **At startup**. Action:
  **Start a program**, program `python`, arguments `bot.py`, **Start in** the bot's folder. On the
  **Settings** tab, tick **If the task fails, restart every 1 minute**, and untick **Stop the task
  if it runs longer than**.
- **Linux:** a systemd service with `WorkingDirectory=` the bot's folder,
  `ExecStart=/usr/bin/python3 bot.py` and `Restart=always`.

## Worlds with several servers

`WORLD_NAME` counts every server the list shows under that world, and adds them up. Upper and
lower case don't matter. A server gets its world in one of these ways:

- **Enhanced Edition:** set `world_name` in each server's NWN2ServerMod config, the same on each.
- **1.23:** set `World` in each server's `xp_serverlist.ini` ([xp_serverlist](../plugins/xp_serverlist)),
  the same on each, or add the world after a `|` on each server's line in
  [data/known-servers.txt](../data/known-servers.txt), with a pull request. One or the other: the
  file's wins.

If your servers have no world name on the list, list their addresses in `SERVER_ADDRESS` instead.
The result is the same.

A server of the world that is offline is left out of the total, and `/population` shows it as
`offline`.

## Messages

As set up above, the bot never posts in your Discord. It only changes its status, and answers
`/population` privately to whoever typed it.

You can turn on two kinds of message, each to a channel you choose. Put the channel's id in
`.env`: turn on Developer Mode in Discord (User Settings, Advanced), right-click the channel, and
choose **Copy Channel ID**. The bot needs **View Channel** and **Send Messages** there. Both can
be the same channel.

| Setting | What is posted |
|---|---|
| `ALERT_CHANNEL_ID` | Problems, and changes of where the counts come from: a mirror not answering, the counts moving to another mirror or to the game server itself, the server listed offline, nothing answering at all, a channel or file the bot can't write to. Each is one line when it happens, not one a minute. |
| `POPULATION_CHANNEL_ID` | Players logging in and out: "+2 logged in — 14/96 online (was 12)" |

Set `COMMAND_PUBLIC=1` to have `/population` answer in the channel for everyone to see.

## Settings

All of them are in `.env`. Only the token and one of the first three are needed.

| Setting | Default | What it does |
|---|---|---|
| `DISCORD_BOT_TOKEN` | | The bot's token |
| `SERVER_ADDRESS` | | One `host:port`, or several separated by commas |
| `WORLD_NAME` | | A world's name as the list shows it **(only for multi-server PWs) |
| `MODULE_NAME` | | One server by module name. Names aren't unique, so prefer the address. |
| `STATUS_ONLINE` | `{players}/{max} players online` | The status. `{servers}` is how many servers are online. |
| `STATUS_OFFLINE` | `server offline` | The status when every server is offline |
| `STATUS_UNAVAILABLE` | `population: unavailable` | The status when the count can't be read |
| `COMMAND_NAME` | `population` | The slash command. Empty for none. |
| `COMMAND_PUBLIC` | `0` | `1` shows the command's answer to everyone, not only to the person who asked |
| `ALERT_CHANNEL_ID` | `0` | A channel for problems and changes of source. `0` posts none. |
| `POPULATION_CHANNEL_ID` | `0` | A channel for players logging in and out. `0` posts none. |
| `POPULATION_CSV` | | A file to append each change to, such as `logs/population.csv` |
| `POLL_INTERVAL_SECONDS` | `60` | How often the count is read |
| `DIRECT_QUERY` | `1` | `0` stops the bot asking the game server itself |
| `HOLD_LAST_GOOD_SECONDS` | `300` | How long the last count stays up when nothing answers |
| `MIRRORS_URL` | this repository's [data/mirrors.txt](../data/mirrors.txt) | Where the list of mirrors is read |
| `MIRRORS_REFRESH_SECONDS` | `3600` | How often it is read again |
| `MIRRORS_CACHE` | `logs/mirrors-cache.txt` | The last copy, used at a start while `MIRRORS_URL` can't be reached |

Restart the bot after changing `.env`.

## Where the count comes from

Each minute the bot stops at the first of these that works:

1. **The mirrors**, in the order of `data/mirrors.txt`. The first one that lists a server online
   is used.
2. **The game server itself.** The bot sends it the query the in-game browser sends, to
   `SERVER_ADDRESS` or to the addresses the mirrors last gave. This needs the bot to reach the
   game port over UDP, which it can from anywhere players can.
3. **A mirror's word that the servers are offline.** The status becomes `STATUS_OFFLINE`.
4. **The last count**, for `HOLD_LAST_GOOD_SECONDS`.

Only when all four fail does the status show `STATUS_UNAVAILABLE`.

The log has a line when the source or the status changes, not one a minute.

## Troubleshooting

| What you see | What to do |
|---|---|
| `... is not listed` | The name or address doesn't match the list. Compare it with the list page: the address in the Direct Connect column, or the world's banner. |
| `Set DISCORD_BOT_TOKEN in .env.` | `.env` is missing, is still named `.env.example`, or isn't in the same folder as `bot.py`. |
| `Improper token has been passed` | The token is wrong. Reset it in the Developer Portal and paste the new one. |
| `/population` doesn't appear | Wait a few minutes and restart Discord. If it still doesn't, invite the bot again with `applications.commands` ticked (step 1). |
| No posts in the channel | Check the channel id, and that the bot may view the channel and send messages there. The log says why a post failed. |
| The status says `population: unavailable` | Run `python bot.py --check`. Its warnings say which source failed. |

## Tests

```
python -m unittest
```
