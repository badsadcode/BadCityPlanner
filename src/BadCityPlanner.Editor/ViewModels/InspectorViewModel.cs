using System.Collections.ObjectModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadCityPlanner.Editor.ViewModels;

/// <summary>Shows the selected entity's fields, or the world's settings when nothing is selected.</summary>
public sealed partial class InspectorViewModel : ObservableObject
{
    private readonly EditorSession _session;
    /// <summary>What the current fields were built for; they are rebuilt when it changes.</summary>
    private string _shape = "";

    [ObservableProperty] private string _title = "", _subtitle = "";
    [ObservableProperty] private bool _canLevelGround, _isArea, _canMakeGroup;

    public InspectorViewModel(EditorSession session)
    {
        _session = session;
        Properties = new PropertyList(() => Selected?.Properties, (label, name, change) =>
        {
            if (Selected is { Id: var id }) _session.Edit(label, e => e.Put(e.Get<Entity>(id) with { Properties = change(e.Get<Entity>(id).Properties) }), name is null ? null : $"{id}:property {name}");
        });
        session.Changed += Refresh;
        Refresh();
    }

    public ObservableCollection<Field> Fields { get; } = [];
    public PropertyList Properties { get; }

    private Entity? Selected =>
        _session.Selection.Count == 1 && _session.World.TryGet<Entity>(_session.Selection.First(), out var e) ? e : null;

    private void Refresh()
    {
        var entity = Selected;
        // Liquids, bridges and tunnels have fields that others do not have.
        var shape = $"{(entity as Area)?.Surface}|{(entity as Road)?.Structure}|{_session.World.GetHashCode()}|{RuntimeHelpers.GetHashCode(_session.Library)}|{entity?.Id}|{_session.Selection.Count}";
        if (shape == _shape)
        {
            foreach (var field in Fields) field.Refresh();
        }
        else
        {
            _shape = shape;
            Fields.Clear();
            if (entity is not null) BuildEntity(entity);
            else if (_session.Selection.Count == 0) BuildWorld();
        }
        Properties.Refresh(entity?.Id ?? "");
        IsArea = entity is Area;
        CanMakeGroup = _session.CanMakeGroup;
        CanLevelGround = _session.Selection.Any(new WorldEdit(_session.World).CanLevelUnder);
        (Title, Subtitle) = entity is not null ? (TypeName(entity), entity.Id)
            : _session.Selection.Count > 1 ? ($"{_session.Selection.Count} selected", "Move, rotate, duplicate or delete them together")
            : ("World", "Nothing selected");
    }

    private string TypeName(Entity entity) => entity switch
    {
        WorldObject o => _session.Library.FindObject(o.Type)?.Name ?? o.Type,
        RoadNode => "Junction",
        _ => entity.GetType().Name
    };

    private void BuildWorld()
    {
        Fields.Add(new TextField("Name", () => _session.World.Info.Name, v => SetInfo("name", i => i with { Name = v })));
        Fields.Add(ChoiceField.Keyed("Base ground", Surfaces(), () => _session.World.Info.BaseSurface,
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
                Fields.Add(ChoiceField.Keyed("Type", _session.Library.Objects.Select(t => (t.Key, t.Name)), () => Get<WorldObject>(id)?.Type ?? "", v => SetType(id, v)));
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
                Fields.Add(ChoiceField.Keyed("Surface", Surfaces(liquids: false), () => Get<Road>(id)?.Surface ?? "",
                    v => Set<Road>(id, "surface", r => r with { Surface = v })));
                Fields.Add(new BoolField("Lines", () => Get<Road>(id)?.Lines ?? false, v => Set<Road>(id, "lines", r => r with { Lines = v })));
                break;
            case Area:
                Fields.Add(ChoiceField.Keyed("Surface", Surfaces(), () => Get<Area>(id)?.Surface ?? "",
                    v => Set<Area>(id, "surface", a => a with { Surface = v, WaterLevel = _session.World.LevelForWater(a.Points) })));
                if (entity is Area area && _session.Library.IsLiquid(area.Surface))
                    Fields.Add(Number<Area>(id, "Water level", a => a.WaterLevel, (a, v) => a with { WaterLevel = v }, -1000, 1000, 0.5m));
                Fields.Add(Number<Area>(id, "Layer", a => a.Layer, (a, v) => a with { Layer = (int)v }, -1000, 1000));
                break;
        }
    }

    private IEnumerable<(string Key, string Name)> Surfaces(bool liquids = true) =>
        _session.Library.Surfaces.Where(s => liquids || !s.Liquid).Select(s => (s.Key, s.Name));

    private void SetType(string id, string key) => _session.Edit("Change type", e =>
    {
        var obj = e.Get<WorldObject>(id);
        if (_session.Library.FindObject(key) is not { } now) return;
        // Without the old type there is no telling what was changed on the object, so it keeps everything.
        e.Put(_session.Library.FindObject(obj.Type) is { } old ? obj.Follow(old, now) : obj with { Type = key });
    });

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

    [RelayCommand]
    private void FillArea()
    {
        if (Selected is Area area) _session.FillArea(area);
    }

    [RelayCommand] private void LevelGround() => _session.LevelUnderSelection();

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
