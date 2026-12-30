using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Core.Storage;

namespace BadCityPlanner.Editor;

public enum Tool { Select, Place, Road, Area, Terrain, Note }
public enum TerrainMode { Raise, Lower, Smooth, Flatten }

/// <summary>
/// The open world plus everything the tools share: selection, active tool and its options.
/// The viewport and the panels both talk to this and never to each other.
/// </summary>
public sealed class EditorSession
{
    private readonly HashSet<string> _selection = [];
    private string? _fingerprint;

    public EditorSession() => Open(new World(), null);

    public World World { get; private set; } = null!;
    public EditHistory History { get; private set; } = null!;
    /// <summary>Where the world is saved, or null when it never was.</summary>
    public string? Folder { get; private set; }
    /// <summary>Goes up whenever the world's content changes, so views know when to rebuild.</summary>
    public int WorldVersion { get; private set; }

    public Tool Tool { get; private set; }
    public ObjectType PlaceType { get; set; } = ObjectCatalog.Types[0];
    public Road RoadStyle { get; set; } = RoadPreset.All[0].Style;
    public GroundSurface AreaSurface { get; set; } = GroundSurface.Water;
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
        RoadStructure.Bridge => RoadStyle with { Structure = RoadStructure.Bridge, Arch = BridgeArch },
        RoadStructure.Tunnel => RoadStyle with { Structure = RoadStructure.Tunnel, Arch = -TunnelDip },
        _ => RoadStyle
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

public sealed record RoadPreset(string Name, string Description, Road Style)
{
    private static readonly Road Base = new() { Id = "", StartNode = "", EndNode = "" };

    public static RoadPreset[] All { get; } =
    [
        new("Street", "2 lanes, pavements", Base),
        new("Avenue", "4 lanes, pavements", Base with { Lanes = 4 }),
        new("Highway", "6 lanes", Base with { Lanes = 6, SidewalkWidth = 0 }),
        new("One-way street", "2 lanes, pavements", Base with { OneWay = true }),
        new("Country road", "2 lanes", Base with { SidewalkWidth = 0 }),
        new("Dirt track", "1 lane", Base with { Lanes = 1, SidewalkWidth = 0, Surface = RoadSurface.Dirt }),
    ];
}
