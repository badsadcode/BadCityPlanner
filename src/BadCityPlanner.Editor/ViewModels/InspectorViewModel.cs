using System.Collections.ObjectModel;
using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadCityPlanner.Editor.ViewModels;

/// <summary>Shows the selected entity's fields, or the world's settings when nothing is selected.</summary>
public sealed partial class InspectorViewModel : ObservableObject
{
    public static string[] PropertyKinds { get; } = ["Text", "Number", "Yes/No", "Colour", "Reference"];

    private readonly EditorSession _session;
    /// <summary>What the current fields were built for; they are rebuilt when it changes.</summary>
    private string _shape = "";

    [ObservableProperty] private string _title = "", _subtitle = "";
    [ObservableProperty] private bool _hasProperties, _canLevelGround;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddPropertyCommand))] private string _newPropertyName = "";
    [ObservableProperty] private string _newPropertyKind = PropertyKinds[0];

    public InspectorViewModel(EditorSession session)
    {
        _session = session;
        session.Changed += Refresh;
        Refresh();
    }

    public ObservableCollection<Field> Fields { get; } = [];
    public ObservableCollection<Field> CustomFields { get; } = [];

    private Entity? Selected =>
        _session.Selection.Count == 1 && _session.World.TryGet<Entity>(_session.Selection.First(), out var e) ? e : null;

    private void Refresh()
    {
        var entity = Selected;
        var kinds = entity?.Properties.Select(p => $"{p.Key}:{p.Value.GetType().Name}") ?? [];
        // Water, bridges and tunnels have fields that others do not have.
        var shape = $"{(entity as Area)?.Surface}|{(entity as Road)?.Structure}|{_session.World.GetHashCode()}|{entity?.Id}|{_session.Selection.Count}|{string.Join('|', kinds)}";
        if (shape == _shape)
        {
            foreach (var field in Fields.Concat(CustomFields)) field.Refresh();
        }
        else
        {
            _shape = shape;
            Fields.Clear();
            CustomFields.Clear();
            if (entity is not null) BuildEntity(entity);
            else if (_session.Selection.Count == 0) BuildWorld();
        }
        HasProperties = entity is not null;
        CanLevelGround = _session.Selection.Any(new WorldEdit(_session.World).CanLevelUnder);
        (Title, Subtitle) = entity is not null ? (TypeName(entity), entity.Id)
            : _session.Selection.Count > 1 ? ($"{_session.Selection.Count} selected", "Move, rotate, duplicate or delete them together")
            : ("World", "Nothing selected");
        AddPropertyCommand.NotifyCanExecuteChanged();
    }

    private static string TypeName(Entity entity) => entity switch
    {
        WorldObject o => ObjectCatalog.Find(o.Type)?.DisplayName ?? o.Type,
        RoadNode => "Junction",
        _ => entity.GetType().Name
    };

    private void BuildWorld()
    {
        Fields.Add(new TextField("Name", () => _session.World.Info.Name, v => SetInfo("name", i => i with { Name = v })));
        Fields.Add(ChoiceField.Of("Base ground", () => _session.World.Info.BaseSurface,
            v => SetInfo("base", i => i with { BaseSurface = v })));

        void SetInfo(string field, Func<WorldInfo, WorldInfo> change) =>
            _session.Edit("Change world settings", e => e.Info = change(e.Info), $"world:{field}");
    }

    private void BuildEntity(Entity entity)
    {
        var id = entity.Id;
        if (entity is Note) BuildNote(id);
        Fields.Add(Text<Entity>(id, "Name", e => e.Name, (e, v) => e with { Name = v }));
        switch (entity)
        {
            case WorldObject:
                AddVector<WorldObject>(id, "Position", o => o.Position, (o, v) => o with { Position = v });
                Fields.Add(Number<WorldObject>(id, "Rotation °", o => o.Rotation, (o, v) => o with { Rotation = v }, 0, 360, 15));
                AddVector<WorldObject>(id, "Size", o => o.Size, (o, v) => o with { Size = v }, 0.05m);
                Fields.Add(new ColorField("Colour", () => Get<WorldObject>(id)?.Color ?? "",
                    v => Set<WorldObject>(id, "colour", o => o with { Color = v })));
                break;
            case Road road:
                Fields.Add(ChoiceField.Of("Built as", () => Get<Road>(id)?.Structure ?? default,
                    v => _session.Edit($"Turn road into {v.ToString().ToLowerInvariant()}", e => e.SetStructure(id, v))));
                if (!road.FollowsGround())
                {
                    Fields.Add(Number<Road>(id, "Arch", r => r.Arch, (r, v) => r with { Arch = v }, -200, 200));
                    Fields.Add(NodeHeight(road.StartNode, "Start height"));
                    Fields.Add(NodeHeight(road.EndNode, "End height"));
                }
                Fields.Add(Number<Road>(id, "Lanes", r => r.Lanes, (r, v) => r with { Lanes = (int)v }, 1, 12));
                Fields.Add(Number<Road>(id, "Lane width", r => r.LaneWidth, (r, v) => r with { LaneWidth = v }, 1, 20, 0.25m));
                Fields.Add(Number<Road>(id, "Pavement", r => r.SidewalkWidth, (r, v) => r with { SidewalkWidth = v }, 0, 20, 0.5m));
                Fields.Add(new BoolField("One-way", () => Get<Road>(id)?.OneWay ?? false,
                    v => Set<Road>(id, "one-way", r => r with { OneWay = v })));
                Fields.Add(ChoiceField.Of("Surface", () => Get<Road>(id)?.Surface ?? default,
                    v => Set<Road>(id, "surface", r => r with { Surface = v })));
                break;
            case Area:
                Fields.Add(ChoiceField.Of("Surface", () => Get<Area>(id)?.Surface ?? default,
                    v => Set<Area>(id, "surface", a => a with { Surface = v, WaterLevel = _session.World.LevelForWater(a.Points) })));
                if (entity is Area { Surface: GroundSurface.Water })
                    Fields.Add(Number<Area>(id, "Water level", a => a.WaterLevel, (a, v) => a with { WaterLevel = v }, -1000, 1000, 0.5m));
                Fields.Add(Number<Area>(id, "Layer", a => a.Layer, (a, v) => a with { Layer = (int)v }, -1000, 1000));
                break;
        }
        foreach (var (name, value) in entity.Properties) CustomFields.Add(BuildProperty(id, name, value));
    }

    private NumberField NodeHeight(string node, string label) =>
        Number<RoadNode>(node, label, n => n.Position.Y, (n, v) => n with { Position = n.Position with { Y = v } }, -1000, 1000);

    private void BuildNote(string id)
    {
        Fields.Add(Text<Note>(id, "Note", n => n.Text, (n, v) => n with { Text = v }, multiline: true));
        Fields.Add(ChoiceField.Of("Status", () => Get<Note>(id)?.Status ?? default,
            v => Set<Note>(id, "status", n => n with { Status = v })));
        Fields.Add(Text<Note>(id, "Reply", n => n.Reply, (n, v) => n with { Reply = v }, multiline: true));
        Fields.Add(Text<Note>(id, "Author", n => n.Author, (n, v) => n with { Author = v }));
        Fields.Add(Text<Note>(id, "About (ID)", n => n.Target ?? "", (n, v) => n with { Target = v.Trim() is { Length: > 0 } t ? t : null }));
    }

    private Field BuildProperty(string id, string name, PropertyValue value)
    {
        var remove = new RelayCommand(() => _session.Edit($"Remove {name}", e =>
        {
            var entity = e.Get<Entity>(id);
            e.Put(entity with { Properties = entity.Properties.Remove(name) });
        }));
        return value switch
        {
            NumberValue v => new NumberField(name, () => Read(v).Value, x => Write(new NumberValue(x))) { RemoveCommand = remove },
            BoolValue v => new BoolField(name, () => Read(v).Value, x => Write(new BoolValue(x))) { RemoveCommand = remove },
            ColorValue v => new ColorField(name, () => Read(v).Hex, x => Write(new ColorValue(x))) { RemoveCommand = remove },
            ReferenceValue v => new TextField($"{name} → ID", () => Read(v).Id, x => Write(new ReferenceValue(x.Trim()))) { RemoveCommand = remove },
            TextValue v => new TextField(name, () => Read(v).Value, x => Write(new TextValue(x))) { RemoveCommand = remove },
            _ => throw new NotSupportedException($"No field for {value.GetType().Name}")
        };

        T Read<T>(T fallback) where T : PropertyValue => Get<Entity>(id)?.Properties.GetValueOrDefault(name) as T ?? fallback;
        void Write(PropertyValue v) => Set<Entity>(id, $"property {name}", e => e with { Properties = e.Properties.SetItem(name, v) });
    }

    [RelayCommand] private void LevelGround() => _session.LevelUnderSelection();

    private bool CanAddProperty =>
        NewPropertyName.Trim() is { Length: > 0 } name && Selected is { } entity && !entity.Properties.ContainsKey(name);

    [RelayCommand(CanExecute = nameof(CanAddProperty))]
    private void AddProperty()
    {
        var (id, name) = (Selected!.Id, NewPropertyName.Trim());
        PropertyValue value = Array.IndexOf(PropertyKinds, NewPropertyKind) switch
        {
            1 => new NumberValue(0), 2 => new BoolValue(false), 3 => new ColorValue("#ffffff"), 4 => new ReferenceValue(""), _ => new TextValue("")
        };
        NewPropertyName = "";
        _session.Edit($"Add {name}", e =>
        {
            var entity = e.Get<Entity>(id);
            e.Put(entity with { Properties = entity.Properties.SetItem(name, value) });
        });
    }

    private T? Get<T>(string id) where T : Entity => _session.World.TryGet<T>(id, out var entity) ? entity : null;

    private void Set<T>(string id, string field, Func<T, T> change) where T : Entity
    {
        // Typing and slider drags in one field become one undo step.
        if (Get<T>(id) is not null) _session.Edit($"Change {field}", e => e.Put(change(e.Get<T>(id))), $"{id}:{field}");
    }

    private TextField Text<T>(string id, string label, Func<T, string> read, Func<T, string, T> write, bool multiline = false)
        where T : Entity => new(label, () => Get<T>(id) is { } e ? read(e) : "", v => Set<T>(id, label.ToLowerInvariant(), e => write(e, v ?? "")))
        { IsMultiline = multiline };

    private NumberField Number<T>(string id, string label, Func<T, float> read, Func<T, float, T> write,
        decimal minimum = -1_000_000, decimal maximum = 1_000_000, decimal step = 1) where T : Entity =>
        new(label, () => Get<T>(id) is { } e ? read(e) : 0, v => Set<T>(id, label.ToLowerInvariant(), e => write(e, (float)v)))
        { Minimum = minimum, Maximum = maximum, Step = step };

    private void AddVector<T>(string id, string label, Func<T, Vector3> read, Func<T, Vector3, T> write, decimal minimum = -1_000_000)
        where T : Entity
    {
        for (var axis = 0; axis < 3; axis++)
        {
            var a = axis;
            Fields.Add(Number<T>(id, $"{label} {"XYZ"[a]}", e => read(e)[a], (e, v) =>
            {
                var vector = read(e);
                vector[a] = v;
                return write(e, vector);
            }, minimum));
        }
    }
}
