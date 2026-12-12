# Show Mounts On Map (Core Keeper mod)

> **Multiplayer is untested.** v2 was tested in single player (which does run a separate server and
> client internally). Multiplayer should work; reports are welcome.

Shows every claimed mount (saddled animal) on the minimap and the big map, so you never lose your
Raptor again.

- Each mount is a small dot in its owner's color, drawn at 70% of the player dot size so it is
  easy to tell apart from players. If the owner is offline, the dot is gray.
- Hovering a mount on the big map shows its name (or its type if unnamed), its type and its
  command state (stay / follow / roam), using the game's own translated texts.
- Mounts are shown at any distance, also when far away and unloaded, and right after loading the
  world. A ridden mount is hidden under its rider; a mount that is picked up or dies leaves the map
  within about 2 seconds.

## How it works

The server reads every claimed mount straight from the game: loaded mounts from the live world and
unloaded ones from the game's serialization world, which holds the whole save in memory. For each
mount it keeps one vanilla map-marker entity that is never saved (`DontSerializeCD`) and is placed
far outside the world, so players without the mod never see it. The game replicates markers to
clients at any distance, so no extra network code is needed. The client moves each marker to the
real mount position, draws it as a player dot (Harmony patches on the map UI) and fills in the
tooltip.

## Requirements

- Core Keeper 1.3.1.2 (tested with that version).
- No other mods needed.
- Single player: just install it.
- Multiplayer: the **server/host** needs the mod, and so does every player who wants to see the
  markers. Players without the mod can join and see nothing different. A player with the mod on a
  server without it sees no markers.
- Nothing is written to the world save: the mod can be added or removed at any time.

## Known limitations

- Multiplayer untested (see above).
- Only claimed mounts are shown.
- Far mounts are refreshed 4 times per second. When a mount loads or unloads, its dot may
  disappear for up to about 2 seconds; right after loading the world, mounts near the spawn can
  appear a few seconds late.

## Roadmap

- Multiplayer test with 2 players (owner colors on remote clients, players without the mod).
- Optional server setting: also show mounts to players without the mod, as ordinary map markers.

## Building from source

1. Open the Core Keeper Mod SDK project (Unity 6000.0.x, with the Linux build support module).
2. Copy this repository's contents into `Assets/Show Mounts On Map/` (the folder name matters:
   the mod asset points to that path).
3. In the Mod SDK window: Mod Management, then Build Mod, then Install Mod.

## License

MIT, see [LICENSE](LICENSE).
