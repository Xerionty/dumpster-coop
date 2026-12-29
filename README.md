# Dumpster Co-op

Play [Dumpster Diving Simulator](https://store.steampowered.com/app/3875750/Dumpster_Diving_Simulator/) with up to 4 players. Share one world: dig, sell, drive and run your junk empire together, over Steam, without port forwarding.

![Two players at a dumpster](docs/screenshots/1-together-at-the-dumpster.jpg)

**[Download the newest version](https://github.com/Xerionty/dumpster-coop/releases/latest)** (take `DumpsterCoop-x.y.z.zip`, not the source code)

> **First public version.** It is tested with up to four copies of the game on one PC, but only a few people have played it over the internet. **Make a backup of your save first.**

## What you share

- One wallet, all possessions, quests and reputation
- Dumpsters, bags, boxes and heavy things: hand them over, load the truck together
- Vehicles: one drives, friends ride along and are visible in the seat
- The town itself: the same people, traffic and traffic lights
- Jobs, the phone marketplace, storage auctions, the flea market stall and streaming
- Sleeping: the night passes when everyone is in bed or agrees with F7

| | |
|---|---|
| ![Riding together](docs/screenshots/2-riding-together.jpg) | ![One shared wallet](docs/screenshots/3-one-shared-wallet.jpg) |
| Drive and ride along | One wallet for everyone |

![Sleeping together](docs/screenshots/4-sleeping-together.jpg)

## Install (every player)

1. Close the game. Unpack the whole zip, run `install.bat`.
2. Host: load your world, press **F8**, choose *Open my world to friends*, then *Invite friends*.
3. Friends: start the game and accept the invite.

Everyone needs the same version of the game (1.3.2) and of the mod. Only the host's game is saved. Your saves are in `%USERPROFILE%\AppData\LocalLow\Big Play Pera\DDS\Saves_AS`: copy the slot files to another folder as a backup. `uninstall.bat` removes the mod; your saves stay.

## Updates

When there is a newer version, the main menu says so. Click **Update now**, restart the game, done. The mod checks the download before it replaces anything.

For this it asks GitHub at the start of the game for the newest version number. It sends nothing about you or your game. To turn it off, set `Check = false` in `BepInEx/config/hypervize.dumpstercoop.cfg`.

## Good to know

- After a game update the mod gives a big warning in the main menu. You can leave co-op off until there is a new version of the mod, or copy your saves and try it anyway. The game itself keeps working
- A truck or van has room for three in view. A fourth friend rides along, but is not shown
- Windows. Linux and Steam Deck are not supported yet
- Unofficial fan project, not made or supported by the makers of the game. No game files are included

## Found a bug, or an idea?

[Open an issue](https://github.com/Xerionty/dumpster-coop/issues/new/choose). The form asks what we need to find it. Please do not send the makers of the game bug reports about co-op.

## Credits

**Made by HyperVize**, AI-assisted. Free to use, change and share, as long as you credit HyperVize ([MIT licence](LICENSE)). Uses BepInEx and HarmonyX, see [THIRD-PARTY.txt](installer/THIRD-PARTY.txt).

## Build

`dotnet build src/DumpsterCoop -c Release -p:GameManaged=<game>/DDS_Data/Managed -p:BepInExCore=<BepInEx>/core`

Tests without the game: `dotnet run --project tests/Net.Tests -c Release`. Tests with real copies of the game: `tools/lab`.
