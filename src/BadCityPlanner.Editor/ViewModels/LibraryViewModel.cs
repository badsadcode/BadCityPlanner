using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.Text;
using Avalonia.Media;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Core.Storage;
using BadCityPlanner.Editor.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadCityPlanner.Editor.ViewModels;

public enum LibrarySection { Objects, Surfaces, Roads, Groups }

/// <summary>One line in the list of the library window.</summary>
public sealed partial class LibraryItem(string key) : ObservableObject
{
    public string Key { get; } = key;
    [ObservableProperty] private string _name = "", _detail = "";
    [ObservableProperty] private IBrush? _swatch;
}

/// <summary>
/// Edits a copy of the world's library. The world only changes when it is applied, as one step that can be undone.
/// </summary>
public sealed partial class LibraryViewModel : ObservableObject
{
    /// <summary>Marks types that have no real key yet. They get one from their final name.</summary>
    private const string NewPrefix = "new:";

    private readonly EditorSession _session;
    private readonly IDialogs _dialogs;
    private int _newCount;

    [ObservableProperty] private LibrarySection _section;
    [ObservableProperty] private LibraryItem? _selected;
    [ObservableProperty] private string _filter = "", _keyText = "", _modelText = "";
    [ObservableProperty] private bool _isObject, _hasModel, _hasDesign, _canDesign, _keepProportions;

    public LibraryViewModel(EditorSession session, IDialogs dialogs)
    {
        (_session, _dialogs, Draft) = (session, dialogs, session.Library);
        Properties = new PropertyList(() => SelectedObject?.Properties, (_, _, edit) => Change<ObjectType>(t => t with { Properties = edit(t.Properties) }));
        if (session.PlaceGroup is { } group)
        {
            Section = LibrarySection.Groups;
            ShowItems(group.Key);
        }
        else ShowItems(session.PlaceType?.Key);
    }

    public Library Draft { get; private set; }
    public ObservableCollection<LibraryItem> Items { get; } = [];
    public ObservableCollection<Field> Fields { get; } = [];
    public PropertyList Properties { get; }

    /// <summary>What the selected type looks like changed.</summary>
    public event Action? PreviewChanged;
    /// <summary>The window has done its job.</summary>
    public event Action? CloseRequested;

    public bool ShowsObjects { get => Section == LibrarySection.Objects; set { if (value) Section = LibrarySection.Objects; } }
    public bool ShowsSurfaces { get => Section == LibrarySection.Surfaces; set { if (value) Section = LibrarySection.Surfaces; } }
    public bool ShowsRoads { get => Section == LibrarySection.Roads; set { if (value) Section = LibrarySection.Roads; } }

    public bool ShowsGroups { get => Section == LibrarySection.Groups; set { if (value) Section = LibrarySection.Groups; } }

    private ObjectType? SelectedObject => Section == LibrarySection.Objects && Selected is not null ? Draft.FindObject(Selected.Key) : null;

    // ---- List ----

    partial void OnSectionChanged(LibrarySection value)
    {
        Filter = "";
        ShowItems(null);
        OnPropertyChanged(nameof(ShowsObjects));
        OnPropertyChanged(nameof(ShowsSurfaces));
        OnPropertyChanged(nameof(ShowsRoads));
        OnPropertyChanged(nameof(ShowsGroups));
    }

    partial void OnFilterChanged(string value) => ShowItems(Selected?.Key);

    partial void OnSelectedChanged(LibraryItem? value) => ShowFields();

    private void ShowItems(string? select)
    {
        Items.Clear();
        var keys = Section switch
        {
            LibrarySection.Objects => Draft.Objects.OrderBy(t => t.Category, StringComparer.CurrentCultureIgnoreCase).Select(t => t.Key),
            LibrarySection.Surfaces => Draft.Surfaces.Select(t => t.Key),
            LibrarySection.Groups => Draft.Groups.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).Select(t => t.Key),
            _ => Draft.Roads.Select(t => t.Key)
        };
        foreach (var key in keys)
        {
            var item = new LibraryItem(key);
            Describe(item);
            if (item.Name.Contains(Filter, StringComparison.CurrentCultureIgnoreCase) || item.Detail.Contains(Filter, StringComparison.CurrentCultureIgnoreCase)) Items.Add(item);
        }
        Selected = Items.FirstOrDefault(i => i.Key == select) ?? Items.FirstOrDefault();
    }

    private void Describe(LibraryItem item)
    {
        (item.Name, item.Detail, var color) = Section switch
        {
            LibrarySection.Objects => Draft.FindObject(item.Key) is { } t ? (t.Name, t.Category, t.Color) : default,
            LibrarySection.Surfaces => Draft.FindSurface(item.Key) is { } t ? (t.Name, t.Liquid ? "Liquid" : "", t.Color) : default,
            LibrarySection.Groups => Draft.FindGroup(item.Key) is { } t ? (t.Name, t.Describe(), "") : default,
            _ => RoadOf(item.Key) is { } t ? (t.Name, t.Lanes == 1 ? "1 lane" : $"{t.Lanes} lanes", Draft.SurfaceOf(t.Surface).Color) : default
        };
        item.Swatch = Section == LibrarySection.Groups ? null : PaletteItem.SwatchOf(color);
    }

    private RoadType? RoadOf(string key) => Draft.Roads.FirstOrDefault(r => r.Key == key);

    // ---- Fields ----

    private void ShowFields()
    {
        Fields.Clear();
        IsObject = SelectedObject is not null;
        switch (Section)
        {
            case LibrarySection.Objects when SelectedObject is not null: AddObjectFields(); break;
            case LibrarySection.Surfaces when Selected is not null: AddSurfaceFields(); break;
            case LibrarySection.Roads when Selected is not null: AddRoadFields(); break;
            case LibrarySection.Groups when Selected is not null: Fields.Add(Text<Group>("Name", t => t.Name, (t, v) => t with { Name = v })); break;
        }
        RefreshRest();
    }

    private void RefreshRest()
    {
        if (Selected is not null) Describe(Selected);
        KeyText = Selected is null ? "Nothing selected" : Selected.Key.StartsWith(NewPrefix, StringComparison.Ordinal) ? "New" : Selected.Key;
        var type = SelectedObject;
        HasModel = type?.Model is not null;
        HasDesign = type is { Model: null, Building: not null };
        CanDesign = type is { Model: null, Shape: ObjectShape.Box or ObjectShape.Building or ObjectShape.House };
        ModelText = type?.Model is not { } model ? HasDesign ? "A designed building" : "No model: the shape is used"
            : !Draft.Models.TryGetValue(model, out var file) ? $"{model} is missing" : ModelCache.ProblemWith(file) ?? model;
        Properties.Refresh(Selected?.Key ?? "");
        DuplicateCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        PreviewChanged?.Invoke();
    }

    private void AddObjectFields()
    {
        Fields.Add(Text<ObjectType>("Name", t => t.Name, (t, v) => t with { Name = v }));
        Fields.Add(Text<ObjectType>("Category", t => t.Category, (t, v) => t with { Category = v }));
        // The shape does not show behind a model, but markers are left out of exports either way.
        if (SelectedObject is { Model: null, Building: null } or { Shape: ObjectShape.Marker })
            Fields.Add(ChoiceField.Of("Shape", () => Get<ObjectType>()?.Shape ?? default, v => Change<ObjectType>(t => t with { Shape = v })));
        if (SelectedObject is { Model: not null })
            Fields.Add(new ChoiceField("Turn model", ["0°", "90°", "180°", "270°"], () => $"{Get<ObjectType>()?.ModelTurn ?? 0}°",
            v => Change<ObjectType>(t => TurnTo(t, int.Parse(v.TrimEnd('°'), CultureInfo.InvariantCulture)))));
        foreach (var (axis, label) in new[] { (0, "Width"), (1, "Height"), (2, "Depth") })
            Fields.Add(Number<ObjectType>(label, t => t.Size[axis], (t, v) => t with { Size = Resize(t.Size, axis, v) }, 0.05m, 10000, 0.5m));
        Fields.Add(Color<ObjectType>(t => t.Color, (t, v) => t with { Color = v }));
        Fields.Add(Bool<ObjectType>("Level ground", t => t.LevelGround, (t, v) => t with { LevelGround = v }));
    }

    private void AddSurfaceFields()
    {
        Fields.Add(Text<SurfaceType>("Name", t => t.Name, (t, v) => t with { Name = v }));
        Fields.Add(Color<SurfaceType>(t => t.Color, (t, v) => t with { Color = v }));
        Fields.Add(new BoolField("Liquid", () => Get<SurfaceType>()?.Liquid ?? false, v =>
        {
            Change<SurfaceType>(t => t with { Liquid = v });
            ShowFields();
        }));
        if (Get<SurfaceType>() is not { Liquid: true }) return;
        const string none = "(darker version)";
        Fields.Add(ChoiceField.Keyed("Ground below", [("", none), .. SolidSurfaces()], () => Get<SurfaceType>()?.Bed ?? "",
            v => Change<SurfaceType>(t => t with { Bed = v.Length > 0 ? v : null })));
    }

    private void AddRoadFields()
    {
        Fields.Add(Text<RoadType>("Name", t => t.Name, (t, v) => t with { Name = v }));
        Fields.Add(ChoiceField.Keyed("Surface", SolidSurfaces(), () => Get<RoadType>()?.Surface ?? "", v => Change<RoadType>(t => t with { Surface = v })));
        Fields.Add(Number<RoadType>("Lanes", t => t.Lanes, (t, v) => t with { Lanes = (int)v }, 1, 12));
        Fields.Add(Number<RoadType>("Lane width", t => t.LaneWidth, (t, v) => t with { LaneWidth = v }, 1, 20, 0.25m));
        Fields.Add(Number<RoadType>("Pavement", t => t.SidewalkWidth, (t, v) => t with { SidewalkWidth = v }, 0, 20, 0.5m));
        Fields.Add(Bool<RoadType>("One-way", t => t.OneWay, (t, v) => t with { OneWay = v }));
        Fields.Add(Bool<RoadType>("Lines", t => t.Lines, (t, v) => t with { Lines = v }));
    }

    private IEnumerable<(string Key, string Name)> SolidSurfaces() => Draft.Surfaces.Where(s => !s.Liquid).Select(s => (s.Key, s.Name));

    private Vector3 Resize(Vector3 size, int axis, float value)
    {
        if (KeepProportions && size[axis] > 0) return size * (value / size[axis]);
        size[axis] = value;
        return size;
    }

    /// <summary>A model on its side needs its width and depth the other way round.</summary>
    private static ObjectType TurnTo(ObjectType type, int turn) => type with
    {
        ModelTurn = turn, Size = (turn - type.ModelTurn) / 90 % 2 == 0 ? type.Size : new(type.Size.Z, type.Size.Y, type.Size.X)
    };

    private TextField Text<T>(string label, Func<T, string> read, Func<T, string, T> write) where T : class =>
        new(label, () => Get<T>() is { } t ? read(t) : "", v => Change<T>(t => write(t, v ?? "")));
    private NumberField Number<T>(string label, Func<T, float> read, Func<T, float, T> write, decimal minimum, decimal maximum, decimal step = 1) where T : class =>
        new(label, () => Get<T>() is { } t ? read(t) : 0, v => Change<T>(t => write(t, (float)v))) { Minimum = minimum, Maximum = maximum, Step = step };
    private BoolField Bool<T>(string label, Func<T, bool> read, Func<T, bool, T> write) where T : class =>
        new(label, () => Get<T>() is { } t && read(t), v => Change<T>(t => write(t, v)));
    private ColorField Color<T>(Func<T, string> read, Func<T, string, T> write) where T : class =>
        new("Colour", () => Get<T>() is { } t ? read(t) : "", v => Change<T>(t => write(t, v)));

    /// <summary>The selected type, or null when it is of another kind.</summary>
    private T? Get<T>() where T : class
    {
        if (Selected is not { Key: var key }) return null;
        object? selected = Section switch
        {
            LibrarySection.Objects => Draft.FindObject(key), LibrarySection.Surfaces => Draft.FindSurface(key),
            LibrarySection.Groups => Draft.FindGroup(key), _ => RoadOf(key)
        };
        return selected as T;
    }

    /// <summary>Changes the selected type.</summary>
    private void Change<T>(Func<T, T> change) where T : class
    {
        if (Get<T>() is not { } old) return;
        Draft = change(old) switch
        {
            ObjectType t => Draft with { Objects = Draft.Objects.Replace((ObjectType)(object)old, t) },
            SurfaceType t => Draft with { Surfaces = Draft.Surfaces.Replace((SurfaceType)(object)old, t) },
            RoadType t => Draft with { Roads = Draft.Roads.Replace((RoadType)(object)old, t) },
            Group t => Draft with { Groups = Draft.Groups.Replace((Group)(object)old, t) },
            _ => Draft
        };
        // One field can change others, such as the width when the proportions stay.
        foreach (var field in Fields) field.Refresh();
        RefreshRest();
    }

    // ---- Commands ----

    private string NewKey() => $"{NewPrefix}{++_newCount}";
    private bool HasSelection => Selected is not null;

    [RelayCommand]
    private void Add()
    {
        var key = NewKey();
        Draft = Section switch
        {
            LibrarySection.Objects => Draft with { Objects = Draft.Objects.Add(new ObjectType { Key = key, Name = "New object", Category = SelectedObject?.Category ?? "Other", Size = new(2) }) },
            LibrarySection.Surfaces => Draft with { Surfaces = Draft.Surfaces.Add(new SurfaceType { Key = key, Name = "New surface" }) },
            _ => Draft with { Roads = Draft.Roads.Add(new RoadType { Key = key, Name = "New road", Surface = RoadOf(Selected?.Key ?? "")?.Surface ?? SolidSurfaces().FirstOrDefault().Key ?? "" }) }
        };
        Filter = "";
        ShowItems(key);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Duplicate()
    {
        var key = NewKey();
        if (Get<ObjectType>() is { } o) Draft = Draft with { Objects = Draft.Objects.Add(o with { Key = key, Name = $"{o.Name} copy" }) };
        else if (Get<SurfaceType>() is { } s) Draft = Draft with { Surfaces = Draft.Surfaces.Add(s with { Key = key, Name = $"{s.Name} copy" }) };
        else if (Get<Group>() is { } g) Draft = Draft with { Groups = Draft.Groups.Add(g with { Key = key, Name = $"{g.Name} copy" }) };
        else if (Get<RoadType>() is { } r) Draft = Draft with { Roads = Draft.Roads.Add(r with { Key = key, Name = $"{r.Name} copy" }) };
        Filter = "";
        ShowItems(key);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task Delete()
    {
        var (key, next) = (Selected!.Key, Items.ElementAtOrDefault(Items.IndexOf(Selected) + 1) ?? Items.ElementAtOrDefault(Items.IndexOf(Selected) - 1));
        var world = _session.World;
        switch (Section)
        {
            case LibrarySection.Objects:
                var count = world.All<WorldObject>().Count(o => o.Type == key);
                var groups = Draft.Groups.Where(g => g.Objects.Any(o => o.Type == key)).Select(g => g.Name).ToList();
                if (count + groups.Count > 0 && await _dialogs.Ask("This type is in use", $"The world has {count} × {Selected.Name}. They are deleted together with the type. " +
                        (groups.Count > 0 ? $"These groups lose theirs too: {string.Join(", ", groups)}. " : "") +
                        "You can still cancel the window, or undo it later.", "Cancel", "Delete them too") != 1) return;
                Draft = Draft with { Objects = Draft.Objects.RemoveAll(t => t.Key == key) };
                break;
            case LibrarySection.Surfaces:
                string[] users =
                [
                    .. world.Info.BaseSurface == key ? ["the base ground of the world"] : Array.Empty<string>(),
                    .. world.All<Area>().Count(a => a.Surface == key) is > 0 and var areas ? [$"areas in the world ({areas})"] : Array.Empty<string>(),
                    .. world.All<Road>().Count(r => r.Surface == key) is > 0 and var roads ? [$"roads in the world ({roads})"] : Array.Empty<string>(),
                    .. Draft.Roads.Where(r => r.Surface == key).Select(r => $"the road type {r.Name}"),
                    .. Draft.Surfaces.Where(s => s.Bed == key).Select(s => $"the bed of {s.Name}"),
                    .. Draft.Groups.Where(g => g.Areas.Any(a => a.Surface == key) || g.Roads.Any(r => r.Surface == key)).Select(g => $"the group {g.Name}")
                ];
                if (users.Length > 0)
                {
                    await _dialogs.Ask("This surface is in use", $"{Selected.Name} is used by:\n{string.Join("\n", users.Select(u => $"• {u}"))}\n\nGive them another surface first.", "OK");
                    return;
                }
                Draft = Draft with { Surfaces = Draft.Surfaces.RemoveAll(t => t.Key == key) };
                break;
            case LibrarySection.Groups:
                // What was placed from it does not need it any more.
                Draft = Draft with { Groups = Draft.Groups.RemoveAll(t => t.Key == key) };
                break;
            default:
                // Roads have all their settings themselves, so they do not need their type any more.
                Draft = Draft with { Roads = Draft.Roads.RemoveAll(t => t.Key == key) };
                break;
        }
        ShowItems(next?.Key);
    }

    /// <summary>Makes one object type of each file.</summary>
    [RelayCommand]
    private async Task AddModels()
    {
        var problems = new List<string>();
        string? last = null;
        foreach (var path in await _dialogs.PickFiles("Choose 3D models", "Binary glTF", "*.glb", many: true))
        {
            if (Read(path, problems) is not var (model, name)) continue;
            last = NewKey();
            Draft = Draft with
            {
                Objects = Draft.Objects.Add(new ObjectType
                {
                    Key = last, Name = NameFrom(path), Category = "Models", Model = name, Size = Rounded(model.SizeFor(0))
                })
            };
        }
        if (last is not null)
        {
            Section = LibrarySection.Objects;
            Filter = "";
            ShowItems(last);
        }
        await Report(problems);
    }

    [RelayCommand]
    private async Task ChooseModel()
    {
        var problems = new List<string>();
        if ((await _dialogs.PickFiles("Choose a 3D model", "Binary glTF", "*.glb", many: false)).FirstOrDefault() is { } path &&
            Read(path, problems) is var (model, name))
        {
            Change<ObjectType>(t => t with { Model = name, Size = Rounded(model.SizeFor(t.ModelTurn)) });
            ShowFields();
        }
        await Report(problems);
    }

    [RelayCommand]
    private void RemoveModel()
    {
        Change<ObjectType>(t => t with { Model = null, ModelTurn = 0 });
        ShowFields();
    }

    [RelayCommand]
    private async Task DesignBuilding()
    {
        if (SelectedObject is not { } type) return;
        var used = _session.World.All<WorldObject>().Count(o => o.Type == type.Key);
        if (await _dialogs.DesignBuilding(new(type, used, false, MainViewModel.ExamplesFor(Draft))) is not { } result) return;
        Change<ObjectType>(_ => result.Type);
        ShowFields();
    }

    [RelayCommand]
    private void RemoveDesign()
    {
        Change<ObjectType>(t => t with { Building = null });
        ShowFields();
    }

    [RelayCommand]
    private async Task Import()
    {
        if ((await _dialogs.PickFiles("Choose the library.json of a world or a saved library", "Library", LibraryStore.FileName, many: false)).FirstOrDefault() is not { } path) return;
        try
        {
            var other = LibraryStore.Load(Path.GetDirectoryName(path)!);
            List<string> different =
            [
                .. other.Objects.Where(t => Draft.FindObject(t.Key) is { } mine && !mine.SameAs(t)).Select(t => t.Name),
                .. other.Surfaces.Where(t => Draft.FindSurface(t.Key) is { } mine && mine != t).Select(t => t.Name),
                .. other.Roads.Where(t => RoadOf(t.Key) is { } mine && mine != t).Select(t => t.Name),
                .. other.Groups.Where(t => Draft.FindGroup(t.Key) is { } mine && !mine.SameAs(t)).Select(t => t.Name)
            ];
            var replace = false;
            if (different.Count > 0)
                switch (await _dialogs.Ask("Some types are in both", $"Both libraries have these, but they are not the same:\n{string.Join(", ", different.Take(20))}{(different.Count > 20 ? ", …" : "")}", "Keep mine", "Replace mine", "Cancel"))
                {
                    case 0: break;
                    case 1: replace = true; break;
                    default: return;
                }
            Draft = Draft.Merge(other, replace);
            ShowItems(Selected?.Key);
        }
        catch (Exception e) when (e is WorldFormatException or IOException or UnauthorizedAccessException)
        {
            await _dialogs.Ask("Could not read the library", e.Message, "OK");
        }
    }

    [RelayCommand]
    private async Task Export()
    {
        if (await _dialogs.PickFolder("Choose a folder for the library") is not { } folder) return;
        if (LibraryStore.Exists(folder) && await _dialogs.Ask("Replace this library?", $"There already is a library in\n{folder}", "Cancel", "Replace it") != 1) return;
        try
        {
            LibraryStore.Save(Finished().Library, folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await _dialogs.Ask("Could not save the library", e.Message, "OK");
        }
    }

    [RelayCommand]
    private void Apply()
    {
        var (library, keys) = Finished();
        if (SelectedObject is { } type) (_session.PlaceKey, _session.GroupKey) = (keys.GetValueOrDefault(type.Key, type.Key), "");
        if (Get<Group>() is { } group) _session.GroupKey = keys.GetValueOrDefault(group.Key, group.Key);
        if (!library.SameAs(_session.Library)) _session.Edit("Change library", e => e.ChangeLibrary(library));
        CloseRequested?.Invoke();
    }

    [RelayCommand] private void Cancel() => CloseRequested?.Invoke();

    /// <summary>The draft with real keys, and which key each new type got.</summary>
    private (Library Library, Dictionary<string, string> Keys) Finished()
    {
        var keys = new Dictionary<string, string>();
        Assign(Draft.Objects.Select(t => (t.Key, $"{Slug(t.Category)}.{Slug(t.Name)}")));
        Assign(Draft.Surfaces.Select(t => (t.Key, Slug(t.Name))));
        Assign(Draft.Roads.Select(t => (t.Key, Slug(t.Name))));
        Assign(Draft.Groups.Select(t => (t.Key, Slug(t.Name))));
        return (Draft.WithoutUnusedModels() with
        {
            Objects = [.. Draft.Objects.Select(t => t with { Key = Final(t.Key) })],
            Surfaces = [.. Draft.Surfaces.Select(t => t with { Key = Final(t.Key), Bed = t.Bed is null ? null : Final(t.Bed) })],
            Roads = [.. Draft.Roads.Select(t => t with { Key = Final(t.Key), Surface = Final(t.Surface) })],
            Groups = [.. Draft.Groups.Select(t => t with { Key = Final(t.Key) })]
        }, keys);

        string Final(string key) => keys.GetValueOrDefault(key, key);

        void Assign(IEnumerable<(string Key, string Wanted)> types)
        {
            var list = types.ToList();
            var taken = list.Select(t => t.Key).ToHashSet();
            foreach (var (key, wanted) in list.Where(t => t.Key.StartsWith(NewPrefix, StringComparison.Ordinal)))
            {
                var free = wanted;
                for (var i = 2; !taken.Add(free); i++) free = $"{wanted}-{i}";
                keys[key] = free;
            }
        }
    }

    // ---- Helpers ----

    /// <summary>Turns "Żółty Zamek" into "zolty-zamek", which is easy to type and safe in any file or script.</summary>
    internal static string Slug(string name)
    {
        var result = new StringBuilder();
        foreach (var c in name.ToLowerInvariant().Replace('ł', 'l').Normalize(NormalizationForm.FormD))
            if (char.IsAsciiLetterOrDigit(c)) result.Append(c);
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && result.Length > 0 && result[^1] != '-') result.Append('-');
        return result.ToString().Trim('-') is { Length: > 0 } slug ? slug : "type";
    }

    private static string NameFrom(string path)
    {
        var words = Path.GetFileNameWithoutExtension(path).Replace('_', ' ').Replace('-', ' ').Trim();
        return words.Length == 0 ? "Model" : char.ToUpper(words[0], CultureInfo.CurrentCulture) + words[1..];
    }

    private static Vector3 Rounded(Vector3 size) => new(MathF.Round(size.X, 3), MathF.Round(size.Y, 3), MathF.Round(size.Z, 3));

    private (Model Model, string Name)? Read(string path, List<string> problems)
    {
        try
        {
            var file = new ModelFile(File.ReadAllBytes(path));
            var model = new Model(file.Bytes);
            (Draft, var name) = Draft.AddModel(Path.GetFileName(path), file);
            return (model, name);
        }
        catch (Exception e) when (e is ModelException or IOException or UnauthorizedAccessException)
        {
            problems.Add($"{Path.GetFileName(path)}: {e.Message}");
            return null;
        }
    }

    private async Task Report(List<string> problems)
    {
        if (problems.Count > 0) await _dialogs.Ask("Some models could not be used", string.Join("\n", problems.Take(12)), "OK");
    }

    /// <summary>A tiny world that shows the selected type, with the place to look at and from how far.</summary>
    public (World World, Vector3 Target, float Distance)? Preview()
    {
        var ground = SolidSurfaces().FirstOrDefault().Key ?? "";
        if (SelectedObject is { } type)
            return (Show(ground, type.Create(Vector3.Zero)), new(0, type.Size.Y / 2, 0), Math.Max(3, type.Size.Length() * 1.7f));
        if (Get<SurfaceType>() is { } surface) return (Show(surface.Key), Vector3.Zero, 90);
        if (Get<Group>() is { } chosen)
        {
            var world = Show(ground);
            // Shows changed types already, as they will be once this is applied.
            var library = Draft.FollowTypes(_session.Library);
            if (library.FindGroup(chosen.Key) is not { } group) return null;
            var edit = new WorldEdit(world);
            edit.PlaceGroup(group, Vector2.Zero, 0, levelGround: false);
            new EditHistory(world).Apply(edit.Build("Preview"));
            var radius = group.Objects.Select(o => o.Position).Concat(group.RoadNodes.Select(n => n.Position)).Concat(group.Areas.SelectMany(a => a.Points.Select(p => p.Lift())))
                .Max(p => p.Length());
            return (world, Vector3.Zero, 15 + radius * 2.7f);
        }
        if (Get<RoadType>() is not { } road) return null;
        return (Show(ground, new RoadNode { Id = "a", Position = new(-60, 0, 0) }, new RoadNode { Id = "b", Position = new(60, 0, 0) },
            road.Create() with { Id = "road", StartNode = "a", EndNode = "b" }), Vector3.Zero, 35 + road.Lanes * road.LaneWidth);

        World Show(string baseSurface, params Entity[] entities) => new(new WorldInfo { Library = Draft, BaseSurface = baseSurface }, entities);
    }
}
