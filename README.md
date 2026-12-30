# Bad City Planner

A layout editor for game worlds in the spirit of GTA III, Vice City and San Andreas. Block out roads,
buildings, water and props in 2D or 3D, and pin notes to anything that still needs work.
Worlds are saved as readable JSON that a game, a script or an AI can use.

It is a layout tool: boxes mark where things go, and real models replace them later.

## Run it

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Built for Windows.

```
dotnet run --project src/BadCityPlanner.Editor
```

Add a world folder to open it directly: `dotnet run --project src/BadCityPlanner.Editor -- C:\Worlds\Vice`.
Press **Sample** for an island to play with. Run the tests with `dotnet test`.

## Controls

| Input | What it does |
| --- | --- |
| Mouse wheel | Zoom towards the cursor |
| Middle drag | Move the map |
| Right drag | Turn the camera (3D) or move the map (2D) |
| Tab | Switch between 2D and 3D |
| V, B, R, A, N | Select, Place, Road, Area, Note |
| Shift + click, drag over empty space | Select several things |
| Q / E | Rotate by 15° |
| F | Focus the selection |
| Del, Ctrl+D | Delete, duplicate |
| Enter, right click, Esc | Finish or cancel a drawing |
| Ctrl+Z / Ctrl+Y | Undo, redo |
| Ctrl+S, F5 | Save, read the files again |

Select a road to bend it with its round handles. Roads that cross get a junction.

## Notes

Pin a note to an object or a spot, save, and let someone else work on the files. How to answer notes is in
[docs/world-format.md](docs/world-format.md#answering-notes). Press F5 to see the answers. If the files changed
while you were editing, the editor asks before it overwrites them.

## Code

- `src/BadCityPlanner.Core`: world model, edits with undo, road network, file format. No UI; games and exporters can use it.
- `src/BadCityPlanner.Editor`: the Avalonia app. `EditorSession` is the shared state; `Viewport` draws with OpenGL and handles the tools; `ViewModels` run the panels.
- `tests/BadCityPlanner.Tests`

Rules that keep it simple: entities are immutable, and every change goes through `EditHistory`, so everything can be undone.

To run the editor on Linux without a GPU, use Xvfb with `BADCITY_SOFTWARE_GL=es`.

*Code shall remain understandable to whichever AI inherits this mess.*
