# Show Mounts On Map (Core Keeper mod)

Shows every claimed mount (saddled animal) on the minimap and the big map as a dot in its owner's
color. The tooltip shows the mount's name, type and Stay/Follow mode. Mounts stay on the map at
their last known position even when they are unloaded.

How it works: the server keeps one vanilla map-marker entity per claimed mount (the game saves and
replicates those at any distance); the client draws it with the player-marker prefab.

Status: v1. Tested in single player only; multiplayer is untested.

Copy this folder into `Assets/` of the Core Keeper Mod SDK project to build it.
