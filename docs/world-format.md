# World format, version 6

A world is a folder:

```
world.json            name, base ground, tile size, format version
notes.json            all notes
library.json          the types of objects, surfaces and roads that the world can use, and groups
models/*.glb          the 3D models of those types
tiles/tile_X_Z.json   everything else, split by position
terrain/terrain_X_Z.json   ground heights, only where the ground is not flat
```

Units are metres. X is east, Y is up, **north is -Z**. Rotations are degrees around Y, counter-clockwise from above.

An entity lives in tile `floor(x / tileSize)`, `floor(z / tileSize)`. A road uses its start node's position, and
an area its first point. When editing by hand you may leave an entity in the wrong tile; the next save moves it.

Version 1 had no terrain and no `waterLevel`; version 2 had no bridges and tunnels;
version 3 had no library; version 4 had no groups; version 5 had no building designs. Those worlds still open and are saved as version 6. Up to version 3
they get the standard library.

Every entity has a unique `id`, a `name` (may be empty) and `properties`. IDs never change, so use them to refer to things.
Unknown field names are errors, so typos do not get lost.

## Tiles

```json
{
  "objects": [
    { "id": "obj_k3v9t2mb", "type": "prop.streetlight", "position": [12, 0, -4], "rotation": 90,
      "size": [1.8, 7, 0.6], "color": "#8a3ffc" }
  ],
  "roadNodes": [ { "id": "node_a", "position": [0, 0, 0] }, { "id": "node_b", "position": [80, 0, 0] } ],
  "roads": [
    { "id": "road_a", "startNode": "node_a", "endNode": "node_b", "startHandle": [20, 0, 30], "endHandle": [-20, 0, 30],
      "lanes": 2, "laneWidth": 3.5, "sidewalkWidth": 2, "oneWay": false, "lines": true, "surface": "asphalt" }
  ],
  "areas": [ { "id": "area_a", "surface": "water", "layer": 2, "points": [[0, 0], [40, 0], [40, 30]] } ]
}
```

- **Objects:** `position` is the centre of the base. `type` is the key of an object type in the library; unknown types are kept and drawn as boxes.
- **Roads** connect two nodes; roads sharing a node form a junction. With handles, a road is a cubic Bezier curve. Handles are relative to their own end. Without them it is straight. One-way roads run from start to end. `surface` is the key of a surface in the library. `lines` says whether it has painted lines. `sidewalkWidth` is per side.
  - `structure` is `ground`, `bridge` or `tunnel`. A ground road lies on the terrain: only its shape seen from above counts. A bridge or tunnel ignores the terrain and follows its curve in 3D, from the height of one node to the height of the other.
  - `arch` is how many metres the middle of a bridge or tunnel is above that line; negative dips. To get the 3D curve, add `arch` × 4/3 to the height of both inner control points.
  - Roads that cross without sharing a node pass over each other. The editor makes a junction only when they are less than 3 m apart in height.
  - Things on a bridge, or in a tunnel, are at the height of its surface like anything else: positions are absolute.
  - The terrain has no hole at a tunnel. The editor opens it where less than 6.3 m of ground is above the road surface; an engine has to do the same.
- **Areas** are flat X/Z outlines. They follow the ground. Higher layers cover lower ones. `surface` is the key of a surface in the library. Liquids do not follow the ground: they are level at `waterLevel` (default 0), and higher ground sticks out.

## Library

`library.json` and `models/` describe what the world is built from. A folder with only those two is a library that other
worlds can take over with **Add library…**.

```json
{
  "formatVersion": 6,
  "objects": [
    { "key": "farm.barn", "name": "Barn", "category": "Farm", "shape": "box", "size": [12, 8, 20], "color": "#b04a3a",
      "levelGround": true, "model": "barn.glb", "modelTurn": 90, "properties": { "doors": 2 } },
    { "key": "farm.house", "name": "Farmhouse", "category": "Farm", "shape": "house", "size": [10, 9.6, 12], "color": "#d9a77f",
      "building": { "blocks": [ { "size": [10, 12], "floors": 2, "doors": "front", "roof": "gable", "roofHeight": 3.2 } ] } }
  ],
  "surfaces": [ { "key": "water", "name": "Water", "color": "#2185a8", "liquid": true, "bed": "sand" } ],
  "roads": [ { "key": "street", "name": "Street", "surface": "asphalt", "lanes": 2, "laneWidth": 3.5, "sidewalkWidth": 2, "oneWay": false, "lines": true } ],
  "groups": [ { "key": "farm", "name": "Farm", "objects": [ … ], "roadNodes": [ … ], "roads": [ … ], "areas": [ … ] } ]
}
```

- **Keys** are what the rest of the world refers to. Change the `name` as you like, but not the `key`.
- **Objects** in the world have their own `size`, `color` and `properties`. The ones here are what new objects start
  with. When the library is changed in the editor, objects follow, except for what was changed on the object itself.
  A change by hand does not reach them.
  - `model` is a file in `models/`. It is turned by `modelTurn` (0, 90, 180 or 270), stretched to the size of the
    object, and stands with the middle of its base on the position.
  - `building` is a design from the building designer; a model goes before it. Like a model, it is stretched from its
    own size to the size of the object. See [below](#building-designs).
  - `shape` is how an object with neither of them is drawn: `box`, `building`, `house`, `tree`, `palm`, `bush`, `rock`,
    `streetlight` or `marker`. Markers have no mesh in exports.
- **Surfaces**: `bed` is the ground below a liquid that is the base ground of the world. Where roads meet, surfaces later in the list cover earlier ones.
- **Roads** in the world have all their settings themselves; a road type is only what new ones start with.
- **Groups** are pieces of map to place as a whole. They hold the same entities as a tile, with these differences:
  - Everything is placed around 0, 0, and IDs only count inside the group. Placing it makes new ones.
  - Heights are above the ground at the same spot, normally 0. Raised ends of bridges and tunnels, and things on them,
    are above the ground at 0, 0 instead.
  - `waterLevel` is above the lowest ground on the outline, and `layer` starts at 0.
  - Nothing in the world refers to a group: copies are ordinary entities.

### Building designs

A design has `blocks`, a `trimColor` for frames, ledges and railings, and a `glassColor`. Left, right, front and back
are as seen by someone who stands in front of the building. The middle of the rectangle around all blocks goes to the
position of the object. Fields of a block, all optional:

| Field | Meaning |
|---|---|
| `shape` | `box` or `round` |
| `position`, `size`, `turn` | Middle (right, back), width and depth, and degrees counter-clockwise from above |
| `bottom` | Metres above the ground where it starts |
| `floors`, `floorHeight` | With 0 floors only the roof is left |
| `wallColor` | Without it, walls have the colour of the object |
| `windows` | `none`, `small`, `normal`, `tall`, `band` or `glass` |
| `windowSpacing` | Metres from one window to the next, adjusted to fit the wall |
| `groundFloor` | `windows`, `blank`, `shop`, `gates` or `open` (columns only) |
| `doors`, `balconies`, `awnings` | `none`, `front`, `back`, `left`, `right`, `frontAndBack`, `leftAndRight` or `all` |
| `ledges` | Thin bands around every floor |
| `roof` | `flat`, `gable`, `hip`, `mansard`, `shed`, `sawtooth` or `dome` |
| `roofHeight` | For a flat roof, the height of the wall around it |
| `overhang`, `roofTurned`, `roofColor` | `roofTurned` changes the direction of the ridge or slope |
| `chimney`, `mast` | Metres above the roof, 0 for none |
| `equipment` | Air conditioning and a way up, on flat and mansard roofs |

Heights in `size` of an object type count walls and roofs, not chimneys and masts.

## Terrain

```
{ "heights": [ [0, 0.5, 1.25, …64 numbers], …64 rows ] }
```

A terrain tile is always 256 × 256 m, whatever `tileSize` is, with a height every 4 m. Row `r`, column `c` of
`terrain_X_Z.json` is the ground at x = X·256 + c·4, z = Z·256 + r·4. Rows go from north to south, columns from west
to east. A tile does not repeat the first row or column of its neighbours: read those from the next tile. Where there is
no file, the ground is at 0.

Between the points, each 4 × 4 m cell is two flat triangles, split from its north-west to its south-east corner.

Every `position` in the other files is absolute. The editor keeps things on the ground when it changes; if you edit
heights by hand, adjust the `position` of what stands there too.

## Properties

```json
"properties": {
  "sound": "frogs.ogg", "radius": 25, "lit": true,
  "neon": { "color": "#ff00aa" }, "opens": { "ref": "obj_k3v9t2mb" }
}
```

A `radius` number on an object is shown as a circle on the map.

## Notes

```json
{ "id": "note_a", "text": "Make this streetlight purple", "author": "Tom", "status": "open", "reply": "",
  "position": [12, 7, -4], "target": "obj_k3v9t2mb" }
```

`target` is the entity the note is about. Without one, the note is about its position.

### Answering notes

1. Read the notes in `notes.json` whose `status` is `open`.
2. Find the `target` ID in `tiles/`, or work at `position`.
3. Make the change. For new entities, make up a unique ID with the usual prefix.
4. Set `status` to `done` and say in `reply` what was done. If it is unclear, leave it `open` and ask in `reply`.
