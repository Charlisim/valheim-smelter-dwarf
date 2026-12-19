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

- He appears next to a station when a player is nearby and a public chest is within
  `WorkRadius`, and leaves when no player is around.
- He only uses items found in public player-built chests, and skips a chest while someone
  has it open.
- A station is fed only while a player's game simulates it, which is also the only time it
  smelts.
- Wood goes to the kiln only while the chests hold less coal than `CoalReserve`.
  `FineWood` and `RoundLog` are never burnt unless removed from `IgnoredItems`.
- Before every world save he puts what he carries back into a chest.

## Limits

- The server has no physics or pathfinding. He walks in straight lines between chest and
  station at the height of those pieces, so he passes through walls.
- He does not collect the finished bars.
- Chests holding items from mods the server does not have are left untouched.

## Build

`~/.dotnet-sdk/dotnet build -c Release` writes `build/SmelterDwarf.dll`. `testrig/` is a
separate plugin, not shipped, that builds a smelter, a kiln and a chest at the world centre
of a throwaway world and logs their state, to exercise the dwarf on a server with no client.
