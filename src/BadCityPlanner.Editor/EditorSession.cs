using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Core.Storage;
using BadCityPlanner.Editor.ViewModels;

namespace BadCityPlanner.Editor;

public enum Tool { Select, Place, Road, Area, Fill, Terrain, Note }
public enum TerrainMode { Raise, Lower, Smooth, Flatten }

/// <summary>
/// The open world plus everything the tools share: selection, active tool and its options.
/// The viewport and the panels both talk to this and never to each other.
/// </summary>
public sealed class EditorSession
{
    private readonly HashSet<string> _selection = [];
    private string? _fingerprint;

    public EditorSession()
    {
        Fill = new FillTool(this);
        Grid = new GridTool(this);
        Open(new World(), null);
    }

    public World World { get; private set; } = null!;
    public EditHistory History { get; private set; } = null!;
    /// <summary>Where the world is saved, or null when it never was.</summary>
    public string? Folder { get; private set; }
    /// <summary>Goes up whenever the world's content changes, so views know when to rebuild.</summary>
    public int WorldVersion { get; private set; }

    public Tool Tool { get; private set; }
    public FillTool Fill { get; }
    public GridTool Grid { get; }
    /// <summary>Whether the road tool makes grids inside outlines instead of single roads.</summary>
    public bool DrawsGrid { get; private set; }
    /// <summary>Whether the active tool wants an outline.</summary>
    public bool DrawsOutline => Tool is Tool.Area or Tool.Fill || Tool == Tool.Road && DrawsGrid;
    /// <summary>The tool whose last result can still be adjusted, if any.</summary>
    public OutlineTool? Adjusting => Fill.CanAdjust ? Fill : Grid.CanAdjust ? Grid : null;
    public Library Library => World.Info.Library;
    // What is chosen is remembered by key, so that it survives changes to the library.
    public string PlaceKey { get; set; } = "";
    /// <summary>A group to place instead of a single object, or nothing.</summary>
    public string GroupKey { get; set; } = "";
    public string RoadKey { get; set; } = "";
    public string AreaKey { get; set; } = "";
    /// <summary>What the next object will be, or null when the library has no objects.</summary>
    public ObjectType? PlaceType => Library.FindObject(PlaceKey) ?? Library.Objects.FirstOrDefault();
    public Group? PlaceGroup => Library.FindGroup(GroupKey);
    public RoadType RoadType => Library.Roads.FirstOrDefault(r => r.Key == RoadKey) ?? Library.Roads.FirstOrDefault() ?? new RoadType { Key = "" };
    public SurfaceType AreaSurface => Library.FindSurface(AreaKey) ?? Library.Surfaces.FirstOrDefault(s => s.Liquid) ?? Library.SurfaceOf(World.Info.BaseSurface);
    public RoadStructure RoadStructure { get; set; }
    /// <summary>Extra height in the middle of new bridges.</summary>
    public float BridgeArch { get; set; } = 6;
    /// <summary>How far new tunnels dip in the middle.</summary>
    public float TunnelDip { get; set; }
    /// <summary>
    /// How high the next point of a bridge is above the ground or water, or how deep that of a tunnel is below the ground.
    /// </summary>
    public float PointHeight { get; set; }
    /// <summary>The chosen kind of road, built the chosen way.</summary>
    public Road NewRoad => RoadStructure switch
    {
        RoadStructure.Bridge => RoadType.Create() with { Structure = RoadStructure.Bridge, Arch = BridgeArch },
        RoadStructure.Tunnel => RoadType.Create() with { Structure = RoadStructure.Tunnel, Arch = -TunnelDip },
        _ => RoadType.Create()
    };

    /// <summary>Whether new buildings and roads get level ground.</summary>
    public bool LevelGround { get; set; } = true;
    public TerrainMode TerrainMode { get; set; }
    /// <summary>Brush radius in metres.</summary>
    public float BrushRadius { get; set; } = 30;
    /// <summary>Metres per second when raising; smoothing and flattening use it as a speed too.</summary>
    public float BrushStrength { get; set; } = 10;
    public bool SnapToGrid { get; set; } = true;
    public float GridSize { get; set; } = 1;

    public IReadOnlyCollection<string> Selection => _selection;

    /// <summary>The world's content, selection, tool or options changed.</summary>
    public event Action? Changed;
    /// <summary>A different world was opened.</summary>
    public event Action? Opened;
    /// <summary>Asks the viewport to bring a position into view.</summary>
    public event Action<Vector3>? FocusRequested;
    /// <summary>A note was just created and wants its text typed in.</summary>
    public event Action? NoteCreated;

    public void Open(World world, string? folder)
    {
        World = world;
        History = new EditHistory(world);
        Folder = folder;
        _fingerprint = folder is null ? null : WorldStore.Fingerprint(folder);
        _selection.Clear();
        StopAdjusting();
        WorldVersion++;
        world.Changed += () =>
        {
            WorldVersion++;
            _selection.RemoveWhere(id => !World.TryGet<Entity>(id, out _));
            NotifyChanged();
        };
        Opened?.Invoke();
        NotifyChanged();
    }

    public void Save(string folder)
    {
        WorldStore.Save(World, folder);
        Folder = folder;
        _fingerprint = WorldStore.Fingerprint(folder);
        History.MarkSaved();
        NotifyChanged();
    }

    /// <summary>True when something else, such as Mr. Sage, wrote to the world folder since we last did.</summary>
    public bool ChangedOnDisk => Folder is not null && WorldStore.Fingerprint(Folder) != _fingerprint;

    public void Edit(string label, Action<WorldEdit> change, object? mergeKey = null)
    {
        var edit = new WorldEdit(World);
        change(edit);
        History.Apply(edit.Build(label), mergeKey);
    }

    public void Select(params IEnumerable<string> ids)
    {
        _selection.Clear();
        _selection.UnionWith(ids);
        NotifyChanged();
    }

    public void ToggleSelected(string id)
    {
        if (!_selection.Remove(id)) _selection.Add(id);
        NotifyChanged();
    }

    public void SetTool(Tool tool)
    {
        if (Tool == tool) return;
        Tool = tool;
        StopAdjusting();
        NotifyChanged();
    }

    public void SetDrawsGrid(bool drawsGrid)
    {
        if (DrawsGrid == drawsGrid) return;
        DrawsGrid = drawsGrid;
        StopAdjusting();
        NotifyChanged();
    }

    /// <summary>What the outline tools built last stays as it is.</summary>
    public void StopAdjusting()
    {
        Fill.Stop();
        Grid.Stop();
    }

    /// <summary>Goes on to line the roads of the last grid with objects.</summary>
    public void FillGrid()
    {
        var outline = Grid.Outline;
        SetTool(Tool.Fill);
        Fill.Change(Fill.Settings with { Pattern = FillPattern.AlongRoads });
        Fill.Start(outline);
    }

    /// <summary>Fills an area that is there already, with the settings of the fill tool.</summary>
    public void FillArea(Area area)
    {
        SetTool(Tool.Fill);
        Fill.Start(area.Points);
    }

    /// <summary>The selected object, if it is the only thing selected and some kind of building.</summary>
    public WorldObject? DesignableObject => _selection.Count == 1 && World.TryGet<WorldObject>(_selection.First(), out var obj) &&
        Library.FindObject(obj.Type) is { Building: not null } or { Shape: ObjectShape.Building or ObjectShape.House } or { Shape: ObjectShape.Box, LevelGround: true } ? obj : null;

    /// <summary>Puts a designed building into the library.</summary>
    /// <param name="type">The type with its design.</param>
    /// <param name="asNew">Whether it becomes another type. Otherwise it replaces the one with its key.</param>
    /// <param name="objectId">The object that was designed, which becomes the new type, or null to go on and place it.</param>
    public void SaveBuilding(ObjectType type, bool asNew, string? objectId)
    {
        if (!asNew)
        {
            if (Library.FindObject(type.Key) is { } old && !old.SameAs(type)) Edit("Design building", e => e.ChangeLibrary(Library with { Objects = Library.Objects.Replace(old, type) }));
            return;
        }
        var wanted = $"{LibraryViewModel.Slug(type.Category)}.{LibraryViewModel.Slug(type.Name)}";
        var key = wanted;
        for (var i = 2; Library.FindObject(key) is not null; i++) key = $"{wanted}-{i}";
        var added = type with { Key = key };
        Edit("New building", e =>
        {
            e.Info = e.Info with { Library = Library with { Objects = Library.Objects.Add(added) } };
            if (objectId is not null && e.Get<WorldObject>(objectId) is var obj && Library.FindObject(obj.Type) is { } before) e.Put(obj.Follow(before, added));
        });
        if (objectId is not null) return;
        (PlaceKey, GroupKey) = (key, "");
        SetTool(Tool.Place);
        NotifyChanged();
    }

    /// <summary>Objects, roads and areas can be part of a group. A single one hardly needs it.</summary>
    public bool CanMakeGroup => _selection.Where(id => World.TryGet<Entity>(id, out var e) && e is WorldObject or Road or Area).Take(2).Count() == 2;

    /// <summary>Adds the selection to the library, or replaces a group there, and gets ready to place it.</summary>
    public void SaveGroup(string name, string? replacedKey = null)
    {
        var (key, wanted) = (replacedKey, LibraryViewModel.Slug(name));
        for (var i = 1; key is null; i++)
            if ((i == 1 ? wanted : $"{wanted}-{i}") is var free && Library.FindGroup(free) is null) key = free;
        var group = World.ToGroup(_selection, key, name);
        var index = Library.Groups.ToList().FindIndex(g => g.Key == key);
        var groups = index < 0 ? Library.Groups.Add(group) : Library.Groups.SetItem(index, group);
        Edit("Save group", e => e.Info = e.Info with { Library = Library with { Groups = groups } });
        GroupKey = key;
        Select();
        SetTool(Tool.Place);
        NotifyChanged();
    }

    public void DeleteSelection() => Edit("Delete", e => e.Delete(_selection));

    public void DuplicateSelection()
    {
        List<string> copies = [];
        Edit("Duplicate", e => copies = e.Duplicate(_selection, new Vector3(5, 0, 5)));
        if (copies.Count > 0) Select(copies);
    }

    public void RotateSelection(float degrees) => Edit("Rotate", e => e.Rotate(_selection, degrees));

    public void LiftSelection(float metres) => Edit("Lift", e => e.Lift(_selection, metres), "lift");

    public void LevelUnderSelection() => Edit("Level ground", e => e.LevelUnder(_selection));

    public void AddNote(Vector3 position, string? target)
    {
        var note = new Note { Id = EntityId.New<Note>(), Position = position, Target = target };
        Edit("Add note", e => e.Put(note));
        SetTool(Tool.Select);
        Select(note.Id);
        NoteCreated?.Invoke();
    }

    public void Focus(Vector3 position) => FocusRequested?.Invoke(position);
    public void NotifyChanged() => Changed?.Invoke();

    public Vector3 Snap(Vector3 position) => !SnapToGrid ? position : new(
        MathF.Round(position.X / GridSize) * GridSize, position.Y, MathF.Round(position.Z / GridSize) * GridSize);
}
