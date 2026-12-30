# Bad City Planner

A world editor for any game and any game engine. Block out hills, roads,
buildings, water and props in 2D or 3D, and pin notes to anything that still needs work.
Worlds are saved as readable JSON that a game, a script or an AI can use.

It is a layout tool. Start with the simple shapes that are built in, and add your own object types and 3D models
whenever you have them.

## Run it

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Built for Windows.

```
dotnet run -c Release --project src/BadCityPlanner.Editor
```

Add a world folder to open it directly: `dotnet run -c Release --project src/BadCityPlanner.Editor -- C:\Worlds\Vice`.
Press **Sample** for an island to play with. Run the tests with `dotnet test`.

## Controls

| Input | What it does |
| --- | --- |
| Mouse wheel | Zoom towards the cursor |
| Middle drag | Move the map |
| Right drag | Turn the camera (3D) or move the map (2D) |
| Tab | Switch between 2D and 3D |
| V, B, R, A, L, T, N | Select, Place, Road, Area, Fill, Terrain, Note |
| Shift + click, drag over the ground | Select several things. An area only moves when it is selected already |
| Q / E | Rotate by 15° |
| F | Focus the selection |
| G | Level the ground under the selected objects and roads |
| PageUp / PageDown | Raise or lower the selection; with the road tool, the next point of a bridge or tunnel |
| Shift with the terrain brush | Swap raise and lower |
| [ and ] | Change the brush size |
| Del, Ctrl+D | Delete, duplicate |
| Enter, right click, Esc | Finish or cancel a drawing |
| Ctrl+Z / Ctrl+Y | Undo, redo |
| Ctrl+S, F5 | Save, read the files again |
| Ctrl+E | Export as glTF |
| Ctrl+L | Edit the library |
| Ctrl+G | Save the selection as a group |

Select a road to bend it with its round handles. Roads that cross get a junction.

## Library

Every world has its own library: the objects you can place, the surfaces for ground and roads, and the road types.
Nothing in it is special, so change or delete what you do not need. Press **Library** (Ctrl+L) to edit it.

- **Add models** makes an object type of each `.glb` file, in its real size. You can also give a model to a type that
  you already use: everything placed so far changes with it.
- Types can have custom properties, which every new object gets.
- Objects follow their type when you change it, except for what you changed on the object itself.
- **Save library as** writes the library to a folder. **Add library** takes over one of those, or the one of another
  world: pick its `library.json`.
- Nothing changes before **Apply**, and undo takes it back.

Models must be binary glTF (`.glb`) with their textures inside and without Draco or meshopt compression. They
stand on the middle of their base, wherever their origin is. The editor shows their colours and textures in simple
lighting; exports contain the full materials.

## Buildings

**New building…** below the place palette opens the building designer. For a building that is already there, select it
and press **Design building…**, which is also in the library.

A building is made of blocks: wings, towers, a smaller part on top of a larger one. Each has its own floors, windows,
ground floor, doors, balconies and roof.

- Drag blocks in the plan to move them and their handles to resize them; double-click for the block below. The arrow
  keys move the selected one. The side towards you is the front, where the doors of a new building are.
- **Add wing** and **Add on top** make another block that fits the selected one. Walls inside other blocks disappear.
- **Start from…** takes over the design of another building. **Surprise me** makes one up.
- "Walls" is only the usual colour: every building in the world can have its own. Tick "Own walls" for a block that
  should keep one colour everywhere.
- **Save** changes all buildings of that type. **Save as new** gives only the selected one a new type.
- A building that you stretch in the world stretches its windows too. For more floors, change the design.

## Groups

Build something once, such as a farm or a city block, and place it as often as you like. Select its objects, roads and
areas and press **Save as group…** (Ctrl+G). It goes to the library and shows up at the top of the list of the place
tool. Q and E turn it.

- Copies are ordinary objects, roads and areas. Changing one, or the group, does not change the others.
- Loose ends of its roads join roads that are close, and straight roads get junctions where they cross others.
  Blocks placed side by side share the road between them. Curved roads only join at their ends.
- Everything follows the ground at the new place. The shape of the ground itself and notes are not part of a group.
- To change a group, place it, change the copy, and save that under the same name.
- Groups travel with the library, so other worlds can take them over. Rename or delete them there.

## Fill

Draw an outline with the fill tool (L) and tick what to fill it with: any types from the library. The number next to
a type is its share of the mix. To fill an area that you painted earlier, select it and press "Fill with objects…".

- **Scattered** puts things anywhere, such as a forest or a field of rocks.
- **In rows** follows the longest side of the outline, such as an orchard or a car park.
- **Along roads** lines things up on both sides of the roads inside the outline, with their front to the road. The front
  of a type is its north side. Many models look the other way: set "Turn model" to 180° for their type in the library.

As long as the outline is visible you can change every setting, or press Shuffle for other places. Undo removes the
whole fill at once. Afterwards everything in it is an ordinary object. "Avoid obstacles" keeps roads, water and other
objects free. One fill places at most 5000 objects.

## Road grids

With the road tool, pick **Grid in an outline** under *Draw*, choose a type of road and draw an outline.

- *Width* and *Depth* are the size of the blocks between the roads, stretched a little to fit. Width runs along the
  longest side of the outline; *Turn* changes that. *Vary size* makes the blocks different, and Shuffle picks others.
- The grid joins the roads that are there already and uses them instead of building next to them. The corners you click
  snap to roads. Bridges and tunnels are left alone.
- "Avoid obstacles" leaves out roads that would run into water or objects. There are never dead ends.
- As long as the outline is visible you can change every setting, and the type of road. Undo removes the whole grid.
- **Fill…** goes on to line the new roads with objects, using the [fill tool](#fill).

## Bridges and tunnels

With the road tool, pick **Bridge** or **Tunnel** under *Build as* and click point after point as usual.

- PageUp and PageDown set the height of the next point: above ground or water for bridges, below ground for tunnels.
  The dashed line shows where it goes. *Arch* and *Dip* bend the middle.
- Roads join when they are less than 3 m apart in height. Otherwise one passes over the other.
- To build an existing road as something else, select it and change *Built as*. Its heights are there too.
- A tunnel opens the hillside where there is too little ground above it. Its dashed outline is always visible.
- Buildings, lights and notes can stand on a bridge. Shaping the ground below leaves them alone.

## Terrain

Hold the mouse button to raise, lower, smooth or flatten the ground. Whatever stands on it moves along.
Roads and areas follow the hills; water stays level, so dig below it to get a shore. In a world whose base ground
is water, the sea is at height zero and raised ground becomes an island.

With **Level the ground** on, new buildings get a flat spot and new roads climb evenly from end to end, cutting
through hills and filling valleys. Turn it off to let a road follow the ground as it is.

## Notes

Pin a note to an object or a spot, save, and let someone else work on the files. How to answer notes is in
[docs/world-format.md](docs/world-format.md#answering-notes). Press F5 to see the answers. If the files changed
while you were editing, the editor asks before it overwrites them.

## Into a game engine

**Export** writes one `.glb` file with the ground, roads, buildings and notes, custom properties included. What is in it,
and how to export from a script: [docs/gltf-export.md](docs/gltf-export.md).

The file works in any engine that reads glTF. As an optional extra for Godot, there is a ready project in [`godot`](godot/README.md): export into it, press play, and drive around.

## Code

- `src/BadCityPlanner.Core`: world model, edits with undo, road network, building meshes, file format. No UI; games and exporters can use it.
- `src/BadCityPlanner.Editor`: the Avalonia app. `EditorSession` is the shared state; `Viewport` draws with OpenGL and handles the tools; `BuildingViewModel` and `BuildingPlan` are the building designer; `Models` reads `.glb` files; `Export` writes glTF; `ViewModels` run the panels.
- `tests/BadCityPlanner.Tests`
- `godot`: optional, nothing else depends on it: the add-on that completes exported worlds in Godot, and a test drive.

Rules that keep it simple: entities are immutable, and every change goes through `EditHistory`, so everything can be undone.

To run the editor on Linux without a GPU, use Xvfb with `BADCITY_SOFTWARE_GL=es`.

*Code shall remain understandable to whichever AI inherits this mess.*
