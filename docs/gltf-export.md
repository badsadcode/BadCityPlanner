# glTF export

**Export** (Ctrl+E) writes the world as one binary glTF 2.0 file (`.glb`). Without a window:

```
dotnet run -c Release --project src/BadCityPlanner.Editor -- C:\Worlds\Vice --export C:\Game\vice.glb
```

The exit code is 0 when it worked. The file is replaced as a whole, so export again whenever the world changes, and
keep your own work in a scene that uses the file rather than in the file.

Metres, Y up, X east, north is -Z: the same as in the [world format](world-format.md), so positions match.

## What is in it

```
<world name>
  Ground     one mesh per 256 m terrain tile ("Ground X Z"), plus "Sea" or "Surroundings" up to 2 km further out
  Roads      one node per road; bridges and tunnels have their mesh here, ground roads are part of the ground
  Areas      one node per area; water areas have their mesh here, the others are part of the ground
  Buildings, Nature, Props, …    one node per object, grouped by the category of its type
  Notes      one empty node per note
```

- A node is called by its name or type, followed by its ID: `Starfish Bridge road_3pszqd28`. The ID never changes.
- `extras` on a node holds the entity as it is in the world files, custom properties included, plus `kind`:
  `object`, `road`, `area` or `note`.
- The origin of an object is the centre of its base and its scale is 1.
- An object whose type has a model in the library has a child node `Model` with everything in that file: nodes,
  materials and textures. The child is moved and scaled so that it fits. Objects share the meshes and textures.
  Animations, bones, lights and cameras are left out.
- A designed building also has a child node `Model`, scaled to the size of the object. Buildings of one design and
  colour share the mesh. It is made of real geometry, one material per kind of part, with texture coordinates in metres.
- Other objects have a simple shape as their mesh. Objects that look the same share it.
- Markers are empty nodes, because a spawn point is not something to bump into.
- Materials are named after the surfaces in the library, such as `Grass` or `Asphalt`. The other names are fixed:
  `Pavement`, `White line`, `Yellow line`, `Bridge concrete`, `Tunnel portal`, `Tunnel wall`, `Tunnel ceiling`. Simple
  shapes use their colour, e.g. `#e08fa0`, with ` windows` or ` glow` behind it. Parts of designed
  buildings are called `Wall`, `Roof`, `Glass`, `Trim`, `Door`, `Metal` and `Chimney`, with their colour behind it. Every name is there once; a second
  material with the same name gets a number. Replace them in the engine by name.

## Good to know

- Nothing lies on top of something else at the same height: roads are cut out of the grass and lines out of the roads,
  so nothing flickers. Tunnels leave real holes in the ground.
- There is no collision data, because glTF has no standard for it. Generate it from the meshes under Ground and Roads.
- There are no lights, only glowing lamps.
- The [Godot add-on](../godot/README.md) adds both by itself.
- There is no traffic data beyond the `extras`. Nodes and curves of roads are in the world files.
