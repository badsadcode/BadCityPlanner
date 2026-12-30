using System.Collections.ObjectModel;
using Avalonia.Media;
using BadCityPlanner.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadCityPlanner.Editor.ViewModels;

/// <summary>One editable line in the inspector.</summary>
public abstract partial class Field(string label) : ObservableObject
{
    public string Label { get; } = label;
    /// <summary>Set for custom properties, which can be removed.</summary>
    public IRelayCommand? RemoveCommand { get; init; }
    public bool CanRemove => RemoveCommand is not null;

    /// <summary>Reads the value from the world again, without writing it back.</summary>
    public abstract void Refresh();
}

public abstract class Field<T>(string label, Func<T> read, Action<T> write) : Field(label)
{
    private T _value = read();

    public T Value
    {
        get => _value;
        set
        {
            if (EqualityComparer<T>.Default.Equals(_value, value)) return;
            _value = value;
            OnPropertyChanged();
            if (IsValid(value)) write(value);
        }
    }

    protected virtual bool IsValid(T value) => true;

    public override void Refresh()
    {
        var current = read();
        if (EqualityComparer<T>.Default.Equals(_value, current)) return;
        _value = current;
        OnPropertyChanged(nameof(Value));
    }
}

public sealed class TextField(string label, Func<string> read, Action<string> write) : Field<string>(label, read, write)
{
    public bool IsMultiline { get; init; }
    public double MinHeight => IsMultiline ? 74 : 0;
    public TextWrapping Wrapping => IsMultiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
}

/// <summary>Null while the box is empty; the world keeps the last number until a new one is typed.</summary>
public sealed class NumberField(string label, Func<double> read, Action<double> write)
    : Field<decimal?>(label, () => ToDecimal(read()), v => write((double)v!.Value))
{
    public decimal Minimum { get; init; } = -1_000_000;
    public decimal Maximum { get; init; } = 1_000_000;
    public decimal Step { get; init; } = 1;

    protected override bool IsValid(decimal? value) => value is not null;

    // Files may hold numbers outside decimal's range.
    private static decimal ToDecimal(double value) => Math.Round((decimal)Math.Clamp(value, -1e15, 1e15), 3);
}

public sealed class BoolField(string label, Func<bool> read, Action<bool> write) : Field<bool>(label, read, write);

public sealed class ColorField(string label, Func<string> read, Action<string> write)
    : Field<Color>(label, () => Color.TryParse(read(), out var c) ? c : Colors.Magenta,
        c => write($"#{c.R:x2}{c.G:x2}{c.B:x2}"));

public sealed class ChoiceField(string label, IReadOnlyList<string> options, Func<string> read, Action<string> write)
    : Field<string>(label, read, write)
{
    public IReadOnlyList<string> Options { get; } = options;
    protected override bool IsValid(string value) => value is not null;

    /// <summary>Choices that are shown by name but known by a key.</summary>
    public static ChoiceField Keyed(string label, IEnumerable<(string Key, string Name)> choices, Func<string> read, Action<string> write)
    {
        var list = choices.ToList();
        var current = read();
        if (list.All(c => c.Key != current)) list.Add((current, $"{current} (missing)"));
        var names = list.Select(c => list.Count(other => other.Name == c.Name) > 1 ? $"{c.Name} ({c.Key})" : c.Name).ToList();
        return new(label, names, () => names.ElementAtOrDefault(list.FindIndex(c => c.Key == read())) ?? "", v => write(list[names.IndexOf(v)].Key));
    }

    public static ChoiceField Of<TEnum>(string label, Func<TEnum> read, Action<TEnum> write) where TEnum : struct, Enum =>
        new(label, Enum.GetNames<TEnum>(), () => read().ToString(), v => write(Enum.Parse<TEnum>(v)));
}
