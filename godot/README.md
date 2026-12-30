# Bad City in Godot

A small project for Godot 4.4 or later that turns an exported world into something you can drive around in.

1. In Bad City Planner, press **Export** (Ctrl+E) and save as `world.glb` in this folder.
2. Open the folder in Godot (*Import*, pick `project.godot`) and press F5.

Export to the same file again after a change. Godot notices when you switch back to it.

You start at the spawn point called `Start`, or else at the first one. WASD or arrows drive, Space is the handbrake,
R goes back to the start, N switches between day and night.

## What the add-on does

`addons/bad_city_planner` works on every imported file that comes from the editor. Copy it into your own project and
switch it on under *Project Settings > Plugins*.

| In the world | In Godot |
|---|---|
| Ground, bridges, tunnels, objects | Get collision. Water and bushes don't. |
| Streetlight | Gets a light in its colour, in the group `streetlights` |
| Sound area | Gets a 3D sound player. `radius` is how far it is heard, `sound` a file in `sounds/`. Loop the file in its import settings. |
| Any object | Is in a group named after its type, such as `building.house` |

Everything else you gave an object is in its metadata, so a script can read it:

```gdscript
for shop in get_tree().get_nodes_in_group("building.shop"):
	print(shop.get_meta("extras")["properties"])
```

## Your own models

Models in the library of the world are in the export already. For more, such as doors that open: put a scene named after a type into `models/`, such as `models/building.house.tscn` or `.glb`, and it replaces every
object of that type. Its origin is the centre of its base, and its front looks north (-Z). It keeps its own size, whatever
size the object had, and brings its own collision and lights.

After adding a model or a sound, select `world.glb` in Godot and press *Reimport* in the Import tab.

## Good to know

- `world.glb` is replaced with every export. Build your game in a scene that uses it, as `drive.gd` does, not in the
  imported scene.
- `drive.gd` and its car are for trying out the map. The game should get better ones.
- Notes are empty nodes with their text in the metadata.
