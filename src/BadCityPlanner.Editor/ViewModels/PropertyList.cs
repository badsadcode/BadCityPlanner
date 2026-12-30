using System.Collections.Immutable;
using System.Collections.ObjectModel;
using BadCityPlanner.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadCityPlanner.Editor.ViewModels;

/// <summary>Edits custom properties, wherever they are kept.</summary>
/// <param name="read">Returns the properties, or null when there is nothing to edit now.</param>
/// <param name="change">Replaces them. The name is set while a value is being edited, which may happen many times in a row.</param>
public sealed partial class PropertyList(
    Func<ImmutableSortedDictionary<string, PropertyValue>?> read,
    Action<string, string?, Func<ImmutableSortedDictionary<string, PropertyValue>, ImmutableSortedDictionary<string, PropertyValue>>> change) : ObservableObject
{
    public static string[] Kinds { get; } = ["Text", "Number", "Yes/No", "Colour", "Reference"];

    /// <summary>What the current fields were built for; they are rebuilt when it changes.</summary>
    private string _shape = "";

    [ObservableProperty] private bool _isVisible;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddCommand))] private string _newName = "";
    [ObservableProperty] private string _newKind = Kinds[0];

    public ObservableCollection<Field> Fields { get; } = [];

    /// <param name="owner">Identifies what the properties belong to.</param>
    public void Refresh(string owner)
    {
        var properties = read();
        IsVisible = properties is not null;
        var shape = $"{owner}|{string.Join('|', properties?.Select(p => $"{p.Key}:{p.Value.GetType().Name}") ?? [])}";
        if (shape == _shape)
            foreach (var field in Fields) field.Refresh();
        else
        {
            _shape = shape;
            Fields.Clear();
            foreach (var (name, value) in properties ?? ImmutableSortedDictionary<string, PropertyValue>.Empty) Fields.Add(Build(name, value));
        }
        AddCommand.NotifyCanExecuteChanged();
    }

    private Field Build(string name, PropertyValue value)
    {
        var remove = new RelayCommand(() => change($"Remove {name}", null, p => p.Remove(name)));
        return value switch
        {
            NumberValue v => new NumberField(name, () => Read(v).Value, x => Write(new NumberValue(x))) { RemoveCommand = remove },
            BoolValue v => new BoolField(name, () => Read(v).Value, x => Write(new BoolValue(x))) { RemoveCommand = remove },
            ColorValue v => new ColorField(name, () => Read(v).Hex, x => Write(new ColorValue(x))) { RemoveCommand = remove },
            ReferenceValue v => new TextField($"{name} → ID", () => Read(v).Id, x => Write(new ReferenceValue(x.Trim()))) { RemoveCommand = remove },
            TextValue v => new TextField(name, () => Read(v).Value, x => Write(new TextValue(x))) { RemoveCommand = remove },
            _ => throw new NotSupportedException($"No field for {value.GetType().Name}")
        };

        T Read<T>(T fallback) where T : PropertyValue => read()?.GetValueOrDefault(name) as T ?? fallback;
        void Write(PropertyValue v) => change($"Change property {name}", name, p => p.SetItem(name, v));
    }

    private bool CanAdd => NewName.Trim() is { Length: > 0 } name && read() is { } properties && !properties.ContainsKey(name);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        var name = NewName.Trim();
        PropertyValue value = Array.IndexOf(Kinds, NewKind) switch
        {
            1 => new NumberValue(0), 2 => new BoolValue(false), 3 => new ColorValue("#ffffff"), 4 => new ReferenceValue(""), _ => new TextValue("")
        };
        NewName = "";
        change($"Add {name}", null, p => p.SetItem(name, value));
    }
}
