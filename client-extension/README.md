# Client Extension for the 1.23 client

Skywing's Client Extension fills the 1.23 client's in-game server browser from his master, which is gone, so the
browser stays empty. This `ClientExtension.hdl` is his Client Extension 1.0.0.32 with only the masters changed: it asks
the mirrors in `ClientExtensionMasters.txt` for the server list at the same time and shows the first list it gets.
Skywing's master is asked too, and its list is used only if none of the mirrors answers.

Its version reads 1.0.0.32b. Its update check goes to the first mirror in the file, so Skywing's updater can't replace
it.

It is Skywing's work, shared here so 1.23 players can find a game. It is not under this repository's license.

## Install

You need the Client Extension installed: `NWLauncher.exe` and `ClientExtension.hdl` in the game's folder.

1. Close the game.
2. In the game's folder, rename `ClientExtension.hdl` to `ClientExtension.hdl.old`.
3. Download `ClientExtension.hdl` from this folder and put it in the game's folder.
4. Start the game with `NWLauncher.exe`, as before.

To go back, delete the new `ClientExtension.hdl` and `ClientExtensionMasters.txt`, and rename `ClientExtension.hdl.old`
to `ClientExtension.hdl`.

## The mirrors

The first time the game starts with this copy, it writes `ClientExtensionMasters.txt` next to `ClientExtension.hdl`:
the mirrors at nwn2servers.chrisvall.com, nwn2servers.bgtscc.net, list.sundren.duckdns.org and
servers.nwn2legends.com, one address per line. After that the game only reads the file, so your changes stay.

- To add a mirror, add a line with its address, such as
  `http://list.example.org/NWNMasterServerAPI/NWNMasterServerAPI.svc/ASMX`. Only `http://` addresses work.
- To leave one out, delete its line or put `#` in front of it.
- To get the list back as it came, delete the file; the game writes it again when it next starts.

With no address left in the file, the copy asks Skywing's master alone, as his own copy did. If Windows doesn't let the
game write to its folder (a game under Program Files), it keeps the file in `%LOCALAPPDATA%\VirtualStore` instead,
under the same path.
