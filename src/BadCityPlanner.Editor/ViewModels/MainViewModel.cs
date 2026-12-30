using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia.Media;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Core.Samples;
using BadCityPlanner.Core.Storage;
using BadCityPlanner.Editor.Export;
using BadCityPlanner.Editor.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadCityPlanner.Editor.ViewModels;

public sealed record ToolItem(Tool Tool, string Name, string Shortcut, string Hint, Geometry Icon);
/// <summary>A type or a group that can be placed.</summary>
public sealed record PaletteItem(string Key, string Name, string Category, IBrush? Swatch)
{
    public PaletteItem(ObjectType type) : this(type.Key, type.Name, type.Category, SwatchOf(type.Color)) { }
    public PaletteItem(Group group) : this(group.Key, group.Name, "Group", null) => IsGroup = true;

    public bool IsGroup { get; }

    /// <summary>Colours in files may be wrong; the map shows those in pink too.</summary>
    public static IBrush SwatchOf(string? color)
    {
        var c = WorldColor.Parse(color) * 255;
        return new SolidColorBrush(Color.FromRgb((byte)MathF.Round(c.X), (byte)MathF.Round(c.Y), (byte)MathF.Round(c.Z)));
    }
}
public sealed record RoadItem(RoadType Type)
{
    public string Name => Type.Name;
    public string Description => Describe(Type);

    public static string Describe(RoadType type) =>
        $"{type.Lanes} {(type.Lanes == 1 ? "lane" : "lanes")}{(type.OneWay ? ", one-way" : "")}{(type.SidewalkWidth > 0 ? ", pavements" : "")}";
}
public sealed record TerrainModeItem(TerrainMode Mode, string Description);
public sealed record SurfaceItem(SurfaceType Type)
{
    public string Name => Type.Name;
    public IBrush Swatch { get; } = PaletteItem.SwatchOf(Type.Color);
}
public sealed record NoteItem(Note Note, string About)
{
    public string Text => Note.Text.Length > 0 ? Note.Text : "(empty note)";
    public bool IsDone => Note.Status == NoteStatus.Done;
    public IBrush Dot { get; } = Brush.Parse(Note.Status == NoteStatus.Done ? "#5fd39a" : "#ffb84d");
    public string Reply => Note.Reply;
    public bool HasReply => Note.Reply.Length > 0;
}

/// <summary>Questions only a window can ask.</summary>
public interface IDialogs
{
    Task<string?> PickFolder(string title);
    /// <summary>Returns nothing when the dialog was cancelled.</summary>
    Task<IReadOnlyList<string>> PickFiles(string title, string kind, string pattern, bool many);
    /// <summary>Returns null when the dialog was cancelled, and never an empty text.</summary>
    Task<string?> AskText(string title, string label, string text);
    Task<string?> PickExportFile(string suggestedName);
    /// <summary>Lets the user design a building. Returns null when that was cancelled.</summary>
    Task<BuildingResult?> DesignBuilding(BuildingRequest request);
    /// <summary>Lets the user change the library of the open world.</summary>
    Task EditLibrary(EditorSession session);
    /// <summary>
    /// Returns the index of the pressed button, or -1 when the dialog was closed.
    /// Enter presses the first button, so put the safe choice there.
    /// </summary>
    Task<int> Ask(string title, string message, params string[] buttons);
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IDialogs _dialogs;
    private bool _refreshing;
    private Library? _shownLibrary;

    [ObservableProperty] private string _windowTitle = "", _statusText = "", _cursorText = "", _hint = "";
    [ObservableProperty] private bool _showDoneNotes;
    [ObservableProperty] private string _paletteFilter = "";
    [ObservableProperty] private PaletteItem[] _palette = [];
    [ObservableProperty] private RoadItem[] _roadTypes = [];
    [ObservableProperty] private SurfaceItem[] _surfaces = [];
    [ObservableProperty] private string _notesTitle = "";
    [ObservableProperty] private NoteItem? _selectedNote;
    [ObservableProperty] private bool _isPlacing, _isDrawingRoad, _isDrawingGrid, _isDrawingSingleRoads, _isDrawingArea, _isFilling, _isShapingTerrain, _usesLibrary, _canLevelNew, _canDesign, _isBuildingBridge, _isBuildingTunnel, _isBuildingRaised;

    public MainViewModel(EditorSession session, IDialogs dialogs)
    {
        Session = session;
        _dialogs = dialogs;
        Inspector = new InspectorViewModel(session);
        Fill = new FillViewModel(session);
        Grid = new GridViewModel(session);
        session.Changed += Refresh;
        Refresh();
    }

    public EditorSession Session { get; }
    public InspectorViewModel Inspector { get; }
    public FillViewModel Fill { get; }
    public GridViewModel Grid { get; }
    public ObservableCollection<NoteItem> Notes { get; } = [];

    public static ToolItem[] Tools { get; } =
    [
        new(Tool.Select, "Select", "V", "Click to select, drag to move or to draw a box, Shift adds. Q/E rotate, Del deletes, F focuses.",
            Geometry.Parse("M4,2 L4,20 L9,15 L12.5,22 L15,21 L11.5,14 L18,14 Z")),
        new(Tool.Place, "Place", "B", "Click to place. Q/E rotate, Esc stops.",
            Geometry.Parse("M3,21 L3,9 L10,9 L10,3 L21,3 L21,21 Z M12,6 L12,8 L14,8 L14,6 Z M16,6 L16,8 L18,8 L18,6 Z M12,11 L12,13 L14,13 L14,11 Z M16,11 L16,13 L18,13 L18,11 Z M5,12 L5,14 L7,14 L7,12 Z")),
        new(Tool.Road, "Road", "R", "Click point after point. Crossings connect by themselves. PageUp/PageDown set the height of bridge points. Esc finishes.",
            Geometry.Parse("M8,2 L2,22 L10.5,22 L11,17 L13,17 L13.5,22 L22,22 L16,2 L12.8,2 L12.9,6 L11.1,6 L11.2,2 Z M11.1,9 L12.9,9 L13,14 L11,14 Z")),
        new(Tool.Area, "Area", "A", "Click the corners. Click the first one again, or press Enter, to finish.",
            Geometry.Parse("M12,2 C12,2 4,11 4,15.5 C4,19.5 7.5,22 12,22 C16.5,22 20,19.5 20,15.5 C20,11 12,2 12,2 Z")),
        new(Tool.Fill, "Fill", "L", "Click the corners of the outline to fill. Click the first one again, or press Enter, to finish. Esc keeps the result.",
            Geometry.Parse("M4,2 A3,3 0 1 1 3.9,2 Z M12,5 A3,3 0 1 1 11.9,5 Z M20,2 A3,3 0 1 1 19.9,2 Z M7,12 A3,3 0 1 1 6.9,12 Z M17,11 A3,3 0 1 1 16.9,11 Z M12,17 A3,3 0 1 1 11.9,17 Z")),
        new(Tool.Terrain, "Terrain", "T", "Hold to shape the ground. Shift swaps raise and lower, [ and ] change the brush size.",
            Geometry.Parse("M1,21 L9,6 L13,13 L16,9 L23,21 Z")),
        new(Tool.Note, "Note", "N", "Click anything, or any spot, to pin a note there.",
            Geometry.Parse("M3,3 L21,3 L21,16 L13,16 L8,21 L8,16 L3,16 Z M6,7 L6,8.6 L18,8.6 L18,7 Z M6,11 L6,12.6 L14,12.6 L14,11 Z")),
    ];
    public static TerrainModeItem[] TerrainModes { get; } =
    [
        new(TerrainMode.Raise, "Pull up hills"), new(TerrainMode.Lower, "Dig valleys and lake beds"),
        new(TerrainMode.Smooth, "Soften bumps and edges"), new(TerrainMode.Flatten, "Level to where you press")
    ];
    public static double MinBrushRadius => Viewport.WorldViewport.MinBrushRadius;
    public static double MaxBrushRadius => Viewport.WorldViewport.MaxBrushRadius;
    public static float[] GridSizes { get; } = [1, 2, 5, 10];

    // Lists briefly report "nothing selected" while they rebuild, which must not reach the session.
    public ToolItem? SelectedTool
    {
        get => Tools.First(t => t.Tool == Session.Tool);
        set { if (value is not null) Session.SetTool(value.Tool); }
    }
    public PaletteItem? SelectedPaletteItem
    {
        get => Session.PlaceGroup is { } group ? Palette.FirstOrDefault(p => p.IsGroup && p.Key == group.Key)
            : Palette.FirstOrDefault(p => !p.IsGroup && p.Key == Session.PlaceType?.Key);
        set
        {
            if (value is null) return;
            if (!value.IsGroup) Session.PlaceKey = value.Key;
            Session.GroupKey = value.IsGroup ? value.Key : "";
        }
    }
    public RoadItem? SelectedRoadType
    {
        get => RoadTypes.FirstOrDefault(r => r.Type == Session.RoadType);
        set
        {
            if (value is null || value.Type == Session.RoadType) return;
            Session.RoadKey = value.Type.Key;
            Session.Grid.Update();
        }
    }
    public SurfaceItem? SelectedSurface
    {
        get => Surfaces.FirstOrDefault(s => s.Type == Session.AreaSurface);
        set { if (value is not null) Session.AreaKey = value.Type.Key; }
    }
    public TerrainModeItem? SelectedTerrainMode
    {
        get => TerrainModes.First(m => m.Mode == Session.TerrainMode);
        set { if (value is not null) Session.TerrainMode = value.Mode; }
    }
    public static string[] RoadDrawings { get; } = ["Point by point", "Grid in an outline"];
    public string? RoadDrawing
    {
        get => RoadDrawings[Session.DrawsGrid ? 1 : 0];
        set { if (value is not null) Session.SetDrawsGrid(value == RoadDrawings[1]); }
    }
    public static RoadStructure[] RoadStructures { get; } = Enum.GetValues<RoadStructure>();
    public RoadStructure RoadStructure
    {
        get => Session.RoadStructure;
        set
        {
            if (Session.RoadStructure == value) return;
            Session.RoadStructure = value;
            Session.PointHeight = 0;
            Session.NotifyChanged();
        }
    }
    // Empty boxes keep the last number.
    public decimal? BridgeArch { get => (decimal)Session.BridgeArch; set => Session.BridgeArch = (float)(value ?? (decimal)Session.BridgeArch); }
    public decimal? TunnelDip { get => (decimal)Session.TunnelDip; set => Session.TunnelDip = (float)(value ?? (decimal)Session.TunnelDip); }
    public decimal? PointHeight { get => (decimal)Session.PointHeight; set => Session.PointHeight = (float)(value ?? (decimal)Session.PointHeight); }
    public static decimal MaxPointHeight => (decimal)Viewport.WorldViewport.MaxPointHeight;
    public double BrushRadius
    {
        get => Session.BrushRadius;
        set { Session.BrushRadius = (float)value; OnPropertyChanged(); }
    }
    public double BrushStrength
    {
        get => Session.BrushStrength;
        set { Session.BrushStrength = (float)value; OnPropertyChanged(); }
    }
    public bool LevelGround
    {
        get => Session.LevelGround;
        set
        {
            Session.LevelGround = value;
            Session.Fill.Update();
            Session.Grid.Update();
        }
    }
    public bool SnapToGrid { get => Session.SnapToGrid; set => Session.SnapToGrid = value; }
    public float GridSize { get => Session.GridSize; set => Session.GridSize = value; }

    public string UndoTip => Session.History.UndoLabel is { } label ? $"Undo: {label} (Ctrl+Z)" : "Nothing to undo";
    public string RedoTip => Session.History.RedoLabel is { } label ? $"Redo: {label} (Ctrl+Y)" : "Nothing to redo";

    public void ShowCursor(Vector3? position) =>
        CursorText = position is { } p ? $"X {p.X:0.0}   Z {p.Z:0.0}   height {p.Y:0.0}" : "";

    private void Refresh()
    {
        _refreshing = true;
        var world = Session.World;
        WindowTitle = $"{(Session.History.HasUnsavedChanges ? "● " : "")}{world.Info.Name} – Bad City Planner";
        StatusText = $"{world.All<WorldObject>().Count()} objects   {world.All<Road>().Count()} roads   {world.All<Area>().Count()} areas";
        IsPlacing = Session.Tool == Tool.Place;
        IsDrawingRoad = Session.Tool == Tool.Road;
        IsDrawingGrid = IsDrawingRoad && Session.DrawsGrid;
        IsDrawingSingleRoads = IsDrawingRoad && !Session.DrawsGrid;
        IsDrawingArea = Session.Tool == Tool.Area;
        IsFilling = Session.Tool == Tool.Fill;
        IsShapingTerrain = Session.Tool == Tool.Terrain;
        UsesLibrary = IsPlacing || IsDrawingRoad || IsDrawingArea || IsFilling;
        if (!ReferenceEquals(_shownLibrary, Session.Library)) ShowLibrary();
        IsBuildingBridge = Session.RoadStructure == RoadStructure.Bridge;
        IsBuildingTunnel = Session.RoadStructure == RoadStructure.Tunnel;
        IsBuildingRaised = IsBuildingBridge || IsBuildingTunnel;
        CanLevelNew = IsPlacing || IsDrawingGrid || IsDrawingSingleRoads && !IsBuildingRaised || IsFilling;
        OnPropertyChanged(nameof(PointHeight));
        OnPropertyChanged(nameof(BrushRadius));
        OnPropertyChanged(nameof(SelectedPaletteItem));
        SaveGroupCommand.NotifyCanExecuteChanged();
        CanDesign = Session.DesignableObject is not null;
        Hint = IsDrawingGrid ? "Click the corners of the outline. They snap to roads. Click the first one again, or press Enter, to finish. Esc keeps the result." : SelectedTool!.Hint;
        RefreshNotes();
        OnPropertyChanged(nameof(SelectedTool));
        OnPropertyChanged(nameof(UndoTip));
        OnPropertyChanged(nameof(RedoTip));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        ReloadCommand.NotifyCanExecuteChanged();
        _refreshing = false;
    }

    private void ShowLibrary()
    {
        _shownLibrary = Session.Library;
        // The lists forget their selection when they get new items.
        var (place, group, road, surface) = (Session.PlaceKey, Session.GroupKey, Session.RoadKey, Session.AreaKey);
        Palette = [.. Session.Library.Groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => new PaletteItem(g))
            .Concat(Session.Library.Objects.OrderBy(t => t.Category, StringComparer.CurrentCultureIgnoreCase).Select(t => new PaletteItem(t)))
            .Where(p => p.Name.Contains(PaletteFilter, StringComparison.CurrentCultureIgnoreCase) || p.Category.Contains(PaletteFilter, StringComparison.CurrentCultureIgnoreCase))];
        RoadTypes = [.. Session.Library.Roads.Select(t => new RoadItem(t))];
        Surfaces = [.. Session.Library.Surfaces.Select(t => new SurfaceItem(t))];
        (Session.PlaceKey, Session.GroupKey, Session.RoadKey, Session.AreaKey) = (place, group, road, surface);
        OnPropertyChanged(nameof(SelectedPaletteItem));
        OnPropertyChanged(nameof(SelectedRoadType));
        OnPropertyChanged(nameof(SelectedSurface));
    }

    partial void OnPaletteFilterChanged(string value) => ShowLibrary();

    private void RefreshNotes()
    {
        var all = Session.World.All<Note>().ToList();
        NotesTitle = $"Notes · {all.Count(n => n.Status == NoteStatus.Open)} open";
        var items = all.Where(n => ShowDoneNotes || n.Status == NoteStatus.Open)
            .OrderBy(n => n.Status).ThenBy(n => n.Id, StringComparer.Ordinal).Select(n => new NoteItem(n, AboutText(n))).ToList();
        if (!items.SequenceEqual(Notes))
        {
            Notes.Clear();
            foreach (var item in items) Notes.Add(item);
        }
        SelectedNote = Session.Selection.Count == 1 ? Notes.FirstOrDefault(n => n.Note.Id == Session.Selection.First()) : null;
    }

    private string AboutText(Note note)
    {
        if (note.Target is null) return $"at {note.Position.X:0}, {note.Position.Z:0}";
        if (!Session.World.TryGet<Entity>(note.Target, out var target)) return $"{note.Target} (missing)";
        if (target.Name.Length > 0) return target.Name;
        return target is WorldObject o ? Session.Library.FindObject(o.Type)?.Name ?? o.Type : target.GetType().Name;
    }

    partial void OnShowDoneNotesChanged(bool value) => Refresh();

    partial void OnSelectedNoteChanged(NoteItem? value)
    {
        if (_refreshing || value is null) return;
        Session.Select(value.Note.Id);
        Session.Focus(value.Note.Position);
    }

    // ---- Commands ----

    private bool CanUndo => Session.History.CanUndo;
    private bool CanRedo => Session.History.CanRedo;
    private bool CanReload => Session.Folder is not null;

    [RelayCommand(CanExecute = nameof(CanUndo))] private void Undo() => Session.History.Undo();
    [RelayCommand(CanExecute = nameof(CanRedo))] private void Redo() => Session.History.Redo();
    [RelayCommand] private void Duplicate() => Session.DuplicateSelection();

    private bool CanSaveGroup => Session.CanMakeGroup;

    [RelayCommand(CanExecute = nameof(CanSaveGroup))]
    private async Task SaveGroup()
    {
        if (await _dialogs.AskText("Save as group", "Name of the group", "") is not { } name) return;
        var existing = Session.Library.Groups.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.CurrentCultureIgnoreCase));
        if (existing is not null)
            switch (await _dialogs.Ask("Replace this group?", $"There already is a group called {existing.Name}. Copies that you placed earlier stay as they are.", "Keep both", "Replace it", "Cancel"))
            {
                case 0: existing = null; break;
                case 1: break;
                default: return;
            }
        Session.SaveGroup(name, existing?.Key);
    }

    /// <summary>Designs of the standard library, also in worlds that do not have them, after the ones of this world.</summary>
    internal static IReadOnlyList<ObjectType> ExamplesFor(Library library) =>
        [.. library.Objects.Concat(StandardBuildings.All).Where(t => t.Building is not null).DistinctBy(t => t.Building)];

    [RelayCommand]
    private async Task NewBuilding()
    {
        var type = StandardBuildings.All.First() with { Key = "", Name = "New building" };
        if (await _dialogs.DesignBuilding(new(type, 0, false, ExamplesFor(Session.Library))) is { } result) Session.SaveBuilding(result.Type, asNew: true, null);
    }

    [RelayCommand]
    private async Task DesignBuilding()
    {
        if (Session.DesignableObject is not { } obj || Session.Library.FindObject(obj.Type) is not { } type) return;
        var used = Session.World.All<WorldObject>().Count(o => o.Type == type.Key);
        if (await _dialogs.DesignBuilding(new(type, used, true, ExamplesFor(Session.Library))) is { } result) Session.SaveBuilding(result.Type, result.AsNew, obj.Id);
    }

    [RelayCommand] private Task EditLibrary() => _dialogs.EditLibrary(Session);

    [RelayCommand]
    private async Task New()
    {
        if (await MayDiscard()) Session.Open(new World(), null);
    }

    [RelayCommand]
    private async Task OpenSample()
    {
        if (await MayDiscard()) Session.Open(SampleIsland.Create(), null);
    }

    [RelayCommand]
    private async Task Open()
    {
        if (await MayDiscard() && await _dialogs.PickFolder("Open a world folder") is { } folder) await Load(folder);
    }

    /// <summary>Picks up changes made to the files by someone else, for example answered notes.</summary>
    [RelayCommand(CanExecute = nameof(CanReload))]
    private async Task Reload()
    {
        if (await MayDiscard(offerSave: false)) await Load(Session.Folder!);
    }

    [RelayCommand] private Task Save() => SaveTo(Session.Folder);
    [RelayCommand] private Task SaveAs() => SaveTo(null);

    /// <summary>The name of the world without anything that a file cannot be called.</summary>
    private string FileName =>
        string.Concat(Session.World.Info.Name.Split(Path.GetInvalidFileNameChars())).Trim(' ', '.') is { Length: > 0 } name ? name : "World";

    [RelayCommand]
    private async Task Export()
    {
        if (await _dialogs.PickExportFile(FileName) is not { } path) return;
        // Entities never change, so a copy of the list is enough to go on editing meanwhile.
        var snapshot = new World(Session.World.Info, Session.World.Entities);
        try
        {
            await Task.Run(() => WorldExporter.Export(snapshot, path));
            await _dialogs.Ask("Exported", $"{Path.GetFileName(path)} is ready ({new FileInfo(path).Length / 1e6:0.0} MB).", "OK");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await _dialogs.Ask("Could not export the world", e.Message, "OK");
        }
    }

    public async Task Load(string folder)
    {
        try
        {
            var result = WorldStore.Load(folder);
            Session.Open(result.World, folder);
            var warnings = result.Warnings.Concat(result.World.Info.Library.Models
                .Select(m => (Name: m.Key, Problem: ModelCache.ProblemWith(m.Value))).Where(m => m.Problem is not null).Select(m => $"Model '{m.Name}': {m.Problem}")).ToList();
            if (warnings.Count > 0) await _dialogs.Ask("The world has loose ends", string.Join("\n", warnings.Take(12)), "OK");
        }
        catch (Exception e) when (e is WorldFormatException or IOException or UnauthorizedAccessException)
        {
            await _dialogs.Ask("Could not open the world", e.Message, "OK");
        }
    }

    /// <summary>Returns false when the user cancels or saving fails.</summary>
    private async Task<bool> SaveTo(string? folder)
    {
        if (folder is null)
        {
            if (await PickSaveFolder() is not { } picked) return false;
            folder = picked;
        }
        else if (Session.ChangedOnDisk && await _dialogs.Ask("The files changed on disk",
                     "Someone else changed this world since you opened or saved it. Saving now replaces their changes with yours.\n\n" +
                     "To keep both, cancel, use Save as for your version, and compare the folders.",
                     "Cancel", "Replace their changes") != 1) return false;
        try
        {
            Session.Save(folder);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await _dialogs.Ask("Could not save the world", e.Message, "OK");
            return false;
        }
    }

    /// <summary>An empty folder is used as it is; in any other folder the world gets its own subfolder.</summary>
    private async Task<string?> PickSaveFolder()
    {
        if (await _dialogs.PickFolder("Choose where to save the world") is not { } folder) return null;
        if (!WorldStore.IsWorldFolder(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            folder = Path.Combine(folder, FileName);
        }
        if (!WorldStore.IsWorldFolder(folder)) return folder;
        return await _dialogs.Ask("Replace this world?", $"There already is a world in\n{folder}", "Cancel", "Replace it") == 1 ? folder : null;
    }

    /// <summary>Asks about unsaved changes. Returns true when it is fine to close the current world.</summary>
    public async Task<bool> MayDiscard(bool offerSave = true)
    {
        if (!Session.History.HasUnsavedChanges) return true;
        if (!offerSave)
            return await _dialogs.Ask("Unsaved changes", "Reloading throws away your unsaved changes.", "Cancel", "Reload anyway") == 1;
        return await _dialogs.Ask("Unsaved changes", $"Save the changes to {Session.World.Info.Name}?", "Save", "Don't save", "Cancel") switch
        {
            0 => await SaveTo(Session.Folder),
            1 => true,
            _ => false
        };
    }
}
