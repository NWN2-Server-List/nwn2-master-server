# Client Extension for the 1.23 client

Skywing's Client Extension fills the 1.23 client's in-game server browser from his master, which is gone, so the
browser stays empty. This `ClientExtension.hdl` is his Client Extension 1.0.0.32 with only the masters changed: it asks
the mirrors at nwn2servers.chrisvall.com and nwn2servers.bgtscc.net for the server list at the same time and shows the
first list it gets. Skywing's master is asked too, and its list is used only if neither mirror answers.

Its version reads 1.0.0.32b. Its update check goes to the mirrors, never to Skywing's master, so his updater can't
replace it.

It is Skywing's work, shared here so 1.23 players can find a game. It is not under this repository's license.

## Install

You need the Client Extension installed: `NWLauncher.exe` and `ClientExtension.hdl` in the game's folder.

1. Close the game.
2. In the game's folder, rename `ClientExtension.hdl` to `ClientExtension.hdl.old`.
3. Download `ClientExtension.hdl` from this folder and put it in the game's folder.
4. Start the game with `NWLauncher.exe`, as before.

To go back, delete the new `ClientExtension.hdl` and rename `ClientExtension.hdl.old` to `ClientExtension.hdl`.
