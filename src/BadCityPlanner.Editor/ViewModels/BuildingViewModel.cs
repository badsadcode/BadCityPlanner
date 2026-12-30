using System.Collections.ObjectModel;
using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadCityPlanner.Editor.ViewModels;

/// <param name="Type">The type to design. Without a building it gets a first design in its size.</param>
/// <param name="UsedBy">How many buildings in the world change with it.</param>
/// <param name="MayBeNew">Whether the result can also be saved as another type.</param>
/// <param name="Examples">Types whose design can be taken over.</param>
public sealed record BuildingRequest(ObjectType Type, int UsedBy, bool MayBeNew, IReadOnlyList<ObjectType> Examples);
public sealed record BuildingResult(ObjectType Type, bool AsNew);

/// <summary>One line in the list of blocks.</summary>
public sealed partial class BlockItem : ObservableObject
{
    [ObservableProperty] private string _name = "", _detail = "";
}

/// <summary>Designs one building. Nothing outside the window changes before it is saved.</summary>
public sealed partial class BuildingViewModel : ObservableObject
{
    private sealed record State(BuildingDesign Design, string Name, string Color);

    private readonly BuildingRequest _request;
    private readonly IDialogs _dialogs;
    private readonly Stack<State> _undo = [], _redo = [];
    private readonly Random _random = new();
    private object? _lastMerge;
    private string _shape = "";
    private State _state;

    [ObservableProperty] private int _selectedIndex;
    [ObservableProperty] private ObjectType? _example;
    [ObservableProperty] private string _sizeText = "";

    public BuildingViewModel(BuildingRequest request, IDialogs dialogs)
    {
        (_request, _dialogs) = (request, dialogs);
        _state = new(request.Type.Building ?? StandardBuildings.For(request.Type), request.Type.Name, request.Type.Color);
        Fields.Add(new TextField("Name", () => _state.Name, v => Set(_state with { Name = v ?? "" }, "name")));
        Fields.Add(new ColorField("Walls", () => _state.Color, v => Set(_state with { Color = v }, "color")));
        Fields.Add(new ColorField("Frames", () => Design.TrimColor, v => Set(_state with { Design = Design with { TrimColor = v } }, "trim")));
        Fields.Add(new ColorField("Glass", () => Design.GlassColor, v => Set(_state with { Design = Design with { GlassColor = v } }, "glass")));
        Refresh();
    }

    public BuildingDesign Design => _state.Design;
    // The list can have nothing selected for a moment.
    public BuildingBlock Block => Design.Blocks[Math.Max(0, SelectedIndex)];
    public ObservableCollection<BlockItem> Blocks { get; } = [];
    /// <summary>Settings of the whole building.</summary>
    public ObservableCollection<Field> Fields { get; } = [];
    /// <summary>Settings of the selected block.</summary>
    public ObservableCollection<Field> BlockFields { get; } = [];
    public IReadOnlyList<ObjectType> Examples => _request.Examples;
    public bool MayBeNew => _request.MayBeNew;
    public string UseText => _request.UsedBy switch { 0 => "", 1 => "1 building in the world changes when you save.", var n => $"{n} buildings in the world change when you save." };
    public bool HasChanges => _undo.Count > 0;

    /// <summary>Set when the window can close.</summary>
    public BuildingResult? Result { get; private set; }
    public bool IsFinished { get; private set; }

    /// <summary>The design or the selected block changed.</summary>
    public event Action? Changed;
    public event Action? CloseRequested;

    // ---- Changes ----

    private void Set(State state, object? merge = null)
    {
        if (state == _state) return;
        // Typing in one field or one drag is one step.
        if (merge is null || !merge.Equals(_lastMerge)) _undo.Push(_state);
        _lastMerge = merge;
        _redo.Clear();
        _state = state;
        Refresh();
    }

    private void SetBlocks(IEnumerable<BuildingBlock> blocks, object? merge = null) => Set(_state with { Design = Design with { Blocks = [.. blocks] } }, merge);

    /// <summary>Changes the selected block.</summary>
    /// <param name="change">What to change.</param>
    /// <param name="merge">Changes with the same key directly after each other are undone together.</param>
    public void ChangeBlock(Func<BuildingBlock, BuildingBlock> change, object? merge = null) =>
        SetBlocks(Design.Blocks.SetItem(SelectedIndex, change(Block)), merge is null ? null : (SelectedIndex, merge));

    partial void OnSelectedIndexChanged(int value)
    {
        // Lists report "nothing selected" while they change.
        if (value >= 0 && value < Design.Blocks.Length) Refresh();
    }

    private void Refresh()
    {
        var index = Math.Clamp(SelectedIndex, 0, Design.Blocks.Length - 1);
        while (Blocks.Count > Design.Blocks.Length) Blocks.RemoveAt(Blocks.Count - 1);
        while (Blocks.Count < Design.Blocks.Length) Blocks.Add(new BlockItem());
        SelectedIndex = index;
        for (var i = 0; i < Blocks.Count; i++)
        {
            var b = Design.Blocks[i];
            Blocks[i].Name = $"{(b.Shape == BlockShape.Round ? "Round block" : "Block")} {i + 1}";
            Blocks[i].Detail = $"{(b.Floors == 1 ? "1 floor" : $"{b.Floors} floors")}{(b.Bottom > 0 ? $", from {b.Bottom:0.#} m" : "")}";
        }
        var size = Design.Size;
        SizeText = $"{size.X:0.#} × {size.Z:0.#} m, {size.Y:0.#} m high";
        foreach (var field in Fields) field.Refresh();
        // Some settings only make sense together with others.
        var shape = $"{index} {Block.Shape} {Block.Roof} {Block.WallColor is null}";
        if (shape == _shape) foreach (var field in BlockFields) field.Refresh();
        else
        {
            _shape = shape;
            BlockFields.Clear();
            foreach (var field in MakeBlockFields()) BlockFields.Add(field);
        }
        foreach (var command in new IRelayCommand[] { UndoCommand, RedoCommand, DeleteBlockCommand }) command.NotifyCanExecuteChanged();
        Changed?.Invoke();
    }

    // ---- Fields of a block ----

    private IEnumerable<Field> MakeBlockFields()
    {
        yield return Choice("Shape", b => b.Shape, (b, v) => b with { Shape = v });
        yield return Number("Width", b => b.Size.X, (b, v) => b with { Size = b.Size with { X = v } }, 0.5m, 1000);
        yield return Number("Depth", b => b.Size.Y, (b, v) => b with { Size = b.Size with { Y = v } }, 0.5m, 1000);
        yield return Number("To the right", b => b.Position.X, (b, v) => b with { Position = b.Position with { X = v } }, -1000, 1000);
        yield return Number("To the back", b => b.Position.Y, (b, v) => b with { Position = b.Position with { Y = v } }, -1000, 1000);
        yield return Number("Rotation °", b => b.Turn, (b, v) => b with { Turn = v }, -360, 360, 15);
        yield return Number("Starts at (m)", b => b.Bottom, (b, v) => b with { Bottom = v }, 0, 1000);
        yield return Number("Floors", b => b.Floors, (b, v) => b with { Floors = (int)v }, 0, 300);
        yield return Number("Floor height", b => b.FloorHeight, (b, v) => b with { FloorHeight = v }, 0.5m, 100, 0.1m);

        yield return Choice("Windows", b => b.Windows, (b, v) => b with { Windows = v });
        yield return Number("Spacing", b => b.WindowSpacing, (b, v) => b with { WindowSpacing = v }, 0.5m, 100, 0.25m);
        yield return Choice("Ground floor", b => b.GroundFloor, (b, v) => b with { GroundFloor = v });
        yield return Sides("Doors", b => b.Doors, (b, v) => b with { Doors = v });
        yield return Sides("Awnings", b => b.Awnings, (b, v) => b with { Awnings = v });
        yield return Sides("Balconies", b => b.Balconies, (b, v) => b with { Balconies = v });
        yield return Bool("Ledges", b => b.Ledges, (b, v) => b with { Ledges = v });

        yield return Choice("Roof", b => b.Roof, (b, v) => b with { Roof = v, RoofHeight = HeightFor(b, v) });
        yield return Number("Roof height", b => b.RoofHeight, (b, v) => b with { RoofHeight = v }, 0, 200, 0.2m);
        yield return Color("Roof colour", b => b.RoofColor, (b, v) => b with { RoofColor = v });
        if (Block.Roof is not (RoofShape.Dome or RoofShape.Sawtooth)) yield return Number("Overhang", b => b.Overhang, (b, v) => b with { Overhang = v }, 0, 50, 0.1m);
        if (Block is { Shape: BlockShape.Box, Roof: RoofShape.Gable or RoofShape.Shed or RoofShape.Sawtooth })
            yield return Bool("Turn roof", b => b.RoofTurned, (b, v) => b with { RoofTurned = v });
        if (Block.Roof is RoofShape.Flat or RoofShape.Mansard) yield return Bool("Equipment", b => b.Equipment, (b, v) => b with { Equipment = v });
        yield return Number("Chimney (m)", b => b.Chimney, (b, v) => b with { Chimney = v }, 0, 300, 0.5m);
        yield return Number("Mast (m)", b => b.Mast, (b, v) => b with { Mast = v }, 0, 300, 1);
        yield return Bool("Own walls", b => b.WallColor is not null, (b, v) => b with { WallColor = v ? _state.Color : null });
        if (Block.WallColor is not null) yield return Color("Wall colour", b => b.WallColor ?? "", (b, v) => b with { WallColor = v });
    }

    /// <summary>A flat roof needs a low wall, the others need to rise. Heights that fit already stay.</summary>
    private static float HeightFor(BuildingBlock block, RoofShape roof)
    {
        if (roof == RoofShape.Flat) return Math.Min(block.RoofHeight, 1);
        return block.RoofHeight > 1.2f ? block.RoofHeight : MathF.Round(Math.Min(block.Size.X, block.Size.Y) * (roof == RoofShape.Sawtooth ? 0.12f : 0.3f), 1);
    }

    private NumberField Number(string label, Func<BuildingBlock, float> read, Func<BuildingBlock, float, BuildingBlock> write, decimal minimum, decimal maximum, decimal step = 0.5m) =>
        new(label, () => read(Block), v => ChangeBlock(b => write(b, (float)v), label)) { Minimum = minimum, Maximum = maximum, Step = label == "Floors" ? 1 : step };
    private BoolField Bool(string label, Func<BuildingBlock, bool> read, Func<BuildingBlock, bool, BuildingBlock> write) => new(label, () => read(Block), v => ChangeBlock(b => write(b, v)));
    private ColorField Color(string label, Func<BuildingBlock, string> read, Func<BuildingBlock, string, BuildingBlock> write) =>
        new(label, () => read(Block), v => ChangeBlock(b => write(b, v), label));
    private ChoiceField Choice<T>(string label, Func<BuildingBlock, T> read, Func<BuildingBlock, T, BuildingBlock> write) where T : struct, Enum =>
        ChoiceField.Of(label, () => read(Block), v => ChangeBlock(b => write(b, v)));
    private ChoiceField Sides(string label, Func<BuildingBlock, BlockSides> read, Func<BuildingBlock, BlockSides, BuildingBlock> write) =>
        ChoiceField.Keyed(label, Enum.GetValues<BlockSides>().Select(s => (s.ToString(), s switch
        {
            BlockSides.FrontAndBack => "Front and back", BlockSides.LeftAndRight => "Left and right", _ => s.ToString()
        })), () => read(Block).ToString(), v => ChangeBlock(b => write(b, Enum.Parse<BlockSides>(v))));

    // ---- Commands ----

    private bool CanUndo => _undo.Count > 0;
    private bool CanRedo => _redo.Count > 0;
    private bool CanDelete => Design.Blocks.Length > 1;

    [RelayCommand(CanExecute = nameof(CanUndo))] private void Undo() => Step(_undo, _redo);
    [RelayCommand(CanExecute = nameof(CanRedo))] private void Redo() => Step(_redo, _undo);

    private void Step(Stack<State> from, Stack<State> to)
    {
        to.Push(_state);
        _state = from.Pop();
        _lastMerge = null;
        Refresh();
    }

    /// <summary>A new wing next to the selected block.</summary>
    [RelayCommand]
    private void AddBlock() => Append(Block with
    {
        Position = Block.ToBuilding(new((Block.Size.X + 6) / 2, 0)), Size = new(6, Block.Size.Y), Doors = BlockSides.None, Awnings = BlockSides.None, Chimney = 0, Mast = 0, Equipment = false
    });

    /// <summary>Another part on top of the selected block, a little smaller.</summary>
    [RelayCommand]
    private void AddOnTop() => Append(Block with
    {
        Bottom = Block.WallTop, Size = Vector2.Max(Block.Size - new Vector2(4), Block.Size * 0.6f), GroundFloor = GroundFloor.Windows, Doors = BlockSides.None, Awnings = BlockSides.None, Chimney = 0
    });

    [RelayCommand] private void DuplicateBlock() => Append(Block with { Position = Block.Position + new Vector2(2, 2) });

    private void Append(BuildingBlock block)
    {
        SetBlocks(Design.Blocks.Add(block));
        SelectedIndex = Design.Blocks.Length - 1;
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void DeleteBlock() => SetBlocks(Design.Blocks.RemoveAt(SelectedIndex));

    [RelayCommand]
    private void Surprise()
    {
        var (design, color) = StandardBuildings.Surprise(_random);
        Set(_state with { Design = design, Color = color });
    }

    partial void OnExampleChanged(ObjectType? value)
    {
        if (value?.Building is { } design) Set(_state with { Design = design, Color = value.Color });
    }

    [RelayCommand] private void Save() => Finish(asNew: false);
    [RelayCommand] private void SaveAsNew() => Finish(asNew: true);

    private void Finish(bool asNew)
    {
        var name = _state.Name.Trim() is { Length: > 0 } text ? text : "Building";
        // Two entries with the same name would be hard to tell apart.
        if (asNew && name == _request.Type.Name) name += " 2";
        // Only what was changed here, so that a type that was stretched before keeps its size.
        var type = _request.Type with { Name = name, Color = _state.Color };
        if (type.Building != Design || type.Model is not null) type = type with { Building = Design, Size = Design.Size, Model = null, ModelTurn = 0 };
        Result = new(type, asNew);
        IsFinished = true;
        CloseRequested?.Invoke();
    }

    [RelayCommand]
    private async Task Cancel()
    {
        if (HasChanges && await _dialogs.Ask("Throw away this design?", "Your changes to this building are not saved.", "Go on designing", "Throw away") != 1) return;
        IsFinished = true;
        CloseRequested?.Invoke();
    }

    /// <summary>A tiny world with the building, its front to the camera.</summary>
    public (World World, Vector3 Target, float Distance) Preview()
    {
        var type = new ObjectType { Key = "building", Building = Design, Size = Design.Size, Color = _state.Color };
        var world = new World(new WorldInfo { Library = Library.Standard with { Objects = [type] }, BaseSurface = "grass" }, [type.Create(Vector3.Zero, 180)]);
        return (world, new(0, type.Size.Y / 2, 0), Math.Max(8, type.Size.Length() * 1.5f));
    }
}
