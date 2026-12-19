# SmelterDwarf

A Dvergr who tends the smelters of a Valheim dedicated server. He carries ore and fuel from
nearby chests to smelters, blast furnaces and other stations of that kind, and burns wood
into coal when the chests run low on it.

Server only. Players need no mod: the dwarf is a vanilla creature the server moves, and
stations are fed through the game's own orders.

## Install and remove

Copy `SmelterDwarf.dll` to `BepInEx/plugins/` on the dedicated server. To remove it, delete
the file. The dwarf is never written to the world save and the mod stores nothing in chests
or stations, so nothing is left behind.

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
