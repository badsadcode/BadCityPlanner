using System.Collections.ObjectModel;
using System.Numerics;
using Avalonia.Media;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Core.Samples;
using BadCityPlanner.Core.Storage;
using BadCityPlanner.Editor.Export;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadCityPlanner.Editor.ViewModels;

public sealed record ToolItem(Tool Tool, string Name, string Shortcut, string Hint, Geometry Icon);
public sealed record PaletteItem(ObjectType Type)
{
    public string Name => Type.DisplayName;
    public string Category => Type.Category;
    public IBrush Swatch { get; } = Brush.Parse(Type.Color);
}
public sealed record TerrainModeItem(TerrainMode Mode, string Description);
public sealed record SurfaceItem(GroundSurface Surface, IBrush Swatch);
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
    Task<string?> PickExportFile(string suggestedName);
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

    [ObservableProperty] private string _windowTitle = "", _statusText = "", _cursorText = "", _hint = "";
    [ObservableProperty] private bool _showDoneNotes;
    [ObservableProperty] private string _notesTitle = "";
    [ObservableProperty] private NoteItem? _selectedNote;
    [ObservableProperty] private bool _isPlacing, _isDrawingRoad, _isDrawingArea, _isShapingTerrain, _canLevelNew, _isBuildingBridge, _isBuildingTunnel, _isBuildingRaised;

    public MainViewModel(EditorSession session, IDialogs dialogs)
    {
        Session = session;
        _dialogs = dialogs;
        Inspector = new InspectorViewModel(session);
        session.Changed += Refresh;
        Refresh();
    }

    public EditorSession Session { get; }
    public InspectorViewModel Inspector { get; }
    public ObservableCollection<NoteItem> Notes { get; } = [];

    public static ToolItem[] Tools { get; } =
    [
        new(Tool.Select, "Select", "V", "Click to select, drag to move, Shift adds. Q/E rotate, Del deletes, F focuses.",
            Geometry.Parse("M4,2 L4,20 L9,15 L12.5,22 L15,21 L11.5,14 L18,14 Z")),
        new(Tool.Place, "Place", "B", "Click to place. Q/E rotate, Esc stops.",
            Geometry.Parse("M3,21 L3,9 L10,9 L10,3 L21,3 L21,21 Z M12,6 L12,8 L14,8 L14,6 Z M16,6 L16,8 L18,8 L18,6 Z M12,11 L12,13 L14,13 L14,11 Z M16,11 L16,13 L18,13 L18,11 Z M5,12 L5,14 L7,14 L7,12 Z")),
        new(Tool.Road, "Road", "R", "Click point after point. Crossings connect by themselves. PageUp/PageDown set the height of bridge points. Esc finishes.",
            Geometry.Parse("M8,2 L2,22 L10.5,22 L11,17 L13,17 L13.5,22 L22,22 L16,2 L12.8,2 L12.9,6 L11.1,6 L11.2,2 Z M11.1,9 L12.9,9 L13,14 L11,14 Z")),
        new(Tool.Area, "Area", "A", "Click the corners. Click the first one again, or press Enter, to finish.",
            Geometry.Parse("M12,2 C12,2 4,11 4,15.5 C4,19.5 7.5,22 12,22 C16.5,22 20,19.5 20,15.5 C20,11 12,2 12,2 Z")),
        new(Tool.Terrain, "Terrain", "T", "Hold to shape the ground. Shift swaps raise and lower, [ and ] change the brush size.",
            Geometry.Parse("M1,21 L9,6 L13,13 L16,9 L23,21 Z")),
        new(Tool.Note, "Note", "N", "Click anything, or any spot, to pin a note there.",
            Geometry.Parse("M3,3 L21,3 L21,16 L13,16 L8,21 L8,16 L3,16 Z M6,7 L6,8.6 L18,8.6 L18,7 Z M6,11 L6,12.6 L14,12.6 L14,11 Z")),
    ];
    public static PaletteItem[] Palette { get; } = [.. ObjectCatalog.Types.Select(t => new PaletteItem(t))];
    public static RoadPreset[] RoadPresets => RoadPreset.All;
    public static SurfaceItem[] Surfaces { get; } = [.. Enum.GetValues<GroundSurface>().Select(s =>
    {
        var c = Viewport.SceneBuilder.ColorOf(s) * 255;
        return new SurfaceItem(s, new SolidColorBrush(Color.FromRgb((byte)c.X, (byte)c.Y, (byte)c.Z)));
    })];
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
        get => Palette.First(p => p.Type == Session.PlaceType);
        set { if (value is not null) Session.PlaceType = value.Type; }
    }
    public RoadPreset? SelectedRoadPreset
    {
        get => RoadPresets.First(p => p.Style == Session.RoadStyle);
        set { if (value is not null) Session.RoadStyle = value.Style; }
    }
    public SurfaceItem? SelectedSurface
    {
        get => Surfaces.First(s => s.Surface == Session.AreaSurface);
        set { if (value is not null) Session.AreaSurface = value.Surface; }
    }
    public TerrainModeItem? SelectedTerrainMode
    {
        get => TerrainModes.First(m => m.Mode == Session.TerrainMode);
        set { if (value is not null) Session.TerrainMode = value.Mode; }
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
    public bool LevelGround { get => Session.LevelGround; set => Session.LevelGround = value; }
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
        IsDrawingArea = Session.Tool == Tool.Area;
        IsShapingTerrain = Session.Tool == Tool.Terrain;
        IsBuildingBridge = Session.RoadStructure == RoadStructure.Bridge;
        IsBuildingTunnel = Session.RoadStructure == RoadStructure.Tunnel;
        IsBuildingRaised = IsBuildingBridge || IsBuildingTunnel;
        CanLevelNew = IsPlacing || IsDrawingRoad && !IsBuildingRaised;
        OnPropertyChanged(nameof(PointHeight));
        OnPropertyChanged(nameof(BrushRadius));
        Hint = SelectedTool!.Hint;
        RefreshNotes();
        OnPropertyChanged(nameof(SelectedTool));
        OnPropertyChanged(nameof(UndoTip));
        OnPropertyChanged(nameof(RedoTip));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        ReloadCommand.NotifyCanExecuteChanged();
        _refreshing = false;
    }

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
        return target is WorldObject o ? ObjectCatalog.Find(o.Type)?.DisplayName ?? o.Type : target.GetType().Name;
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
            if (result.Warnings.Count > 0)
                await _dialogs.Ask("The world has loose ends", string.Join("\n", result.Warnings.Take(12)), "OK");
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
