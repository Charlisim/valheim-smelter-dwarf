# SmelterDwarf

A Dvergr who tends the smelters of a Valheim dedicated server. He carries ore and fuel from
nearby chests to smelters, blast furnaces and other stations of that kind, and burns wood
into coal when the chests run low on it.

Server only by default. Players need no mod: the dwarf is a vanilla creature the server moves,
stations are fed through the game's own orders, and anyone can configure the dwarf from in-game
chat (`!enano` / `!dwarf`). Clients that optionally also install `SmelterDwarf.dll` get a
graphical configuration menu (`F7` or `/enano`) synced live with the server, while vanilla
clients keep working untouched.

## Install and remove

Copy `SmelterDwarf.dll` to `BepInEx/plugins/` on the dedicated server. Optionally copy the same
`SmelterDwarf.dll` to `BepInEx/plugins/` on clients that want the graphical configuration menu.
To remove it, delete the file. The dwarf is never written to the world save and the mod stores
nothing in chests or stations, so nothing is left behind.

## Chat commands & UI

All chat commands run on the server and work for both vanilla and modded clients (they are
intercepted privately so they don't spam public chat, and all changes persist to the server `.cfg`):

- `!enano help` — command summary
- `!enano status` — current dwarf state, ranges, blocklists and minimum reserves
- `!enano on` / `!enano off` / `!enano toggle` — enable or disable the dwarf live
- `!enano block <item|station>` / `!enano unblock <item|station>` — block or allow items or stations (Spanish, English or prefab names, e.g. `!enano block lino, cebada`, `!enano block molino`)
- `!enano min <item> <amount>` — always leave at least `<amount>` of that item in chests (e.g. `!enano min madera 100`; `0` removes the reserve)
- `!enano set <radio|dropradio|carbon|carga|lote|velocidad|recoger> <value>` — adjust ranges and thresholds live
- `!enano list` — list known items and stations with `[BLOQ]` and `[min:N]` tags
- `!enano ui` (or `/enano`, or hotkey `F7`) — open the graphical configuration UI (when installed on the client)

Set `Permissions.AdminOnly = true` in the server `.cfg` to restrict edits to `adminlist.txt` admins.

## How he works

He appears next to a station when a player is nearby and a public chest is within
`WorkRadius`, and leaves when no player is around. Each outing is a route with one kind of
item, chosen in this order:

1. A station that is stopped for lack of ore or fuel is served first, even for one unit.
2. Product lying next to the station that made it is taken to a chest once it adds up to
   `MinBatch`, or once that station has finished.
3. Stations that are still running are topped up, when at least `MinBatch` units can be
   moved.

On a route he picks up what a station just dropped before opening chests, takes enough for
every station that wants the item (up to `CarryMax`), visits them all, and stores the rest.
An item goes to the nearest chest that already holds it, else to the nearest empty chest,
else to any chest with room.

- He only uses public player-built chests, and skips one while someone has it open.
- A station is fed only while a player's game simulates it, which is also the only time it
  smelts.
- Wood goes to the kiln only while less coal than `CoalReserve` is around. `FineWood` and
  `RoundLog` are never burnt unless removed from `IgnoredItems`.
- Only what a nearby station makes, lying within `DropRadius` of one, is picked up.
- Before every world save he puts what he carries back into a chest.
- `LogStatus` logs what he sees every ten seconds while he has nothing to do.

## Limits

- The server has no physics. He finds his way on a flat map drawn from the pieces around
  him: he goes round walls, stations and furniture and opens doors, then shuts them. He
  does not know the terrain, moving things or upper floors, and walks straight through
  when there is no way round.
- Chests holding items from mods the server does not have are left untouched.

## Build

`~/.dotnet-sdk/dotnet build -c Release` writes `build/SmelterDwarf.dll`. `testrig/` is a
separate plugin, not shipped. By default it builds a smelter, a kiln and a chest at the world
centre of a throwaway world and logs their state, to exercise the dwarf on a server with no
client. With `SMELTERDWARF_RIG=play` it places them next to the first player who joins.
