# World format, version 1

A world is a folder:

```
world.json            name, base ground, tile size, format version
notes.json            all notes
tiles/tile_X_Z.json   everything else, split by position
```

Units are metres. X is east, Y is up, **north is -Z**. Rotations are degrees around Y, counter-clockwise from above.

An entity lives in tile `floor(x / tileSize)`, `floor(z / tileSize)`. A road uses its start node's position, and
an area its first point. When editing by hand you may leave an entity in the wrong tile; the next save moves it.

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
      "lanes": 2, "laneWidth": 3.5, "sidewalkWidth": 2, "oneWay": false, "surface": "asphalt" }
  ],
  "areas": [ { "id": "area_a", "surface": "water", "layer": 2, "points": [[0, 0], [40, 0], [40, 30]] } ]
}
```

- **Objects:** `position` is the centre of the base. `type` comes from `ObjectCatalog.cs`; unknown types are kept and drawn as boxes.
- **Roads** connect two nodes; roads sharing a node form a junction. With handles, a road is a cubic Bezier curve. Handles are relative to their own end. Without them it is straight. One-way roads run from start to end. `surface` is `asphalt` or `dirt`. `sidewalkWidth` is per side.
- **Areas** are flat X/Z outlines. Higher layers cover lower ones. `surface` is `grass`, `sand`, `concrete`, `dirt` or `water`.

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
