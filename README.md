# Show Mounts On Map (Core Keeper mod)

> **Multiplayer is untested.** v1 was only tested in single player (which does run a separate
> server and client internally). Treat multiplayer as experimental until reported otherwise.

Shows every claimed mount (saddled animal) on the minimap and the big map, so you never lose your
Raptor again.

- Each mount is a small dot in its owner's color, drawn at 70% of the player dot size so it is
  easy to tell apart from players.
- Hovering a mount on the big map shows its name (or its type if unnamed), `Type` and `Mode`
  (Stay / Follow).
- Mounts stay on the map at their last known position, even when they are far away and unloaded.

## How it works

The server keeps one vanilla map-marker entity per claimed mount. The game already saves markers
and replicates them to clients at any distance, so no extra network code is needed. The client
re-skins those markers as player dots (Harmony patches on the map UI) and fills in the tooltip.

## Requirements

- Core Keeper 1.3.1.0 (built against that version).
- The mod must be installed on the **server/host and on every client**. A client without the mod
  only sees ordinary map markers with odd names.
- Uninstalling: the markers stay in the world save as ordinary map markers you can delete.

## Known limitations

- Multiplayer untested (see above).
- If the owner is offline, the dot has no owner color.
- A mount that was never loaded while the mod was active has no marker until a player gets close.
- Markers count as map markers; the "remove all markers" button deletes them (the mod recreates
  them within a second).
- Tooltip text is English only.

## Roadmap (v2)

- Multiplayer test with 2 players (owner colors on remote clients, owner offline fallback).
- The marker position is refreshed by the server 4x per second and replicated, so a ridden mount's
  dot lags behind the player's own dot. Fix: when the mount is loaded on the client, draw the dot
  at the mount's live position; and/or hide the dot while the local player is riding that mount
  (it would sit under the player icon anyway).
- Keep last known positions in the mod's own file and draw the icons at runtime only, so nothing
  is written to the world save.
- Optional `+`-shaped icon (same mechanism as the death `x`: own mini/large map sprites, tinted by
  the owner color) if the plain dot is too easy to confuse.

## Building from source

1. Open the Core Keeper Mod SDK project (Unity 6000.0.x, with the Linux build support module).
2. Copy this repository's contents into `Assets/Show Mounts On Map/` (the folder name matters:
   the mod asset points to that path).
3. In the Mod SDK window: Mod Management, then Build Mod, then Install Mod.

## License

MIT, see [LICENSE](LICENSE).
