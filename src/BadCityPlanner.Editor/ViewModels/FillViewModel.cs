using Avalonia.Media;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadCityPlanner.Editor.ViewModels;

public sealed record PatternItem(FillPattern Pattern, string Name);

/// <summary>A type that can be part of the mix.</summary>
public sealed class FillItem(ObjectType type, FillTool fill, Action changed) : ObservableObject
{
    public ObjectType Type { get; } = type;
    public string Name => Type.Name;
    public string Category => Type.Category;
    public IBrush Swatch { get; } = PaletteItem.SwatchOf(type.Color);

    public bool IsUsed
    {
        get => fill.Shares.ContainsKey(Type.Key);
        set
        {
            if (value == IsUsed) return;
            if (value) fill.Shares[Type.Key] = 1;
            else fill.Shares.Remove(Type.Key);
            OnPropertyChanged();
            OnPropertyChanged(nameof(Share));
            changed();
        }
    }

    public decimal? Share
    {
        get => (decimal)fill.Shares.GetValueOrDefault(Type.Key, 1);
        set
        {
            // Empty while a new number is being typed.
            if (value is not { } share || !IsUsed || share == Share) return;
            fill.Shares[Type.Key] = (float)share;
            changed();
        }
    }
}

/// <summary>The panel of the fill tool.</summary>
public sealed partial class FillViewModel : ObservableObject
{
    private readonly EditorSession _session;
    private Library? _shownLibrary;

    [ObservableProperty] private string _filter = "", _status = "";
    [ObservableProperty] private FillItem[] _items = [];
    [ObservableProperty] private bool _canAdjust;

    public FillViewModel(EditorSession session)
    {
        _session = session;
        session.Changed += Refresh;
        Refresh();
    }

    private FillTool Fill => _session.Fill;

    public static PatternItem[] Patterns { get; } =
    [
        new(FillPattern.Scattered, "Scattered"), new(FillPattern.Rows, "In rows"), new(FillPattern.AlongRoads, "Along roads")
    ];

    public PatternItem? Pattern
    {
        get => Patterns.First(p => p.Pattern == Fill.Settings.Pattern);
        set
        {
            if (value is null || value.Pattern == Fill.Settings.Pattern) return;
            Fill.Change(Fill.Settings with { Pattern = value.Pattern });
        }
    }
    public bool IsAlongRoads => Fill.Settings.Pattern == FillPattern.AlongRoads;

    // Empty boxes keep the last number.
    public decimal? Spacing
    {
        get => (decimal)Fill.Settings.Spacing;
        set { if (value is { } v && v != Spacing) Fill.Change(Fill.Settings with { Spacing = (float)v }); }
    }
    public decimal? Setback
    {
        get => (decimal)Fill.Settings.Setback;
        set { if (value is { } v && v != Setback) Fill.Change(Fill.Settings with { Setback = (float)v }); }
    }
    public decimal? SizeVariation
    {
        get => Math.Round((decimal)Fill.Settings.SizeVariation * 100);
        set { if (value is { } v && v != SizeVariation) Fill.Change(Fill.Settings with { SizeVariation = (float)(v / 100) }); }
    }
    public bool RandomTurn
    {
        get => Fill.Settings.RandomTurn;
        set { if (value != RandomTurn) Fill.Change(Fill.Settings with { RandomTurn = value }); }
    }
    public bool KeepClear
    {
        get => Fill.Settings.KeepClear;
        set { if (value != KeepClear) Fill.Change(Fill.Settings with { KeepClear = value }); }
    }

    partial void OnFilterChanged(string value) => ShowItems();

    private void Refresh()
    {
        if (!ReferenceEquals(_shownLibrary, _session.Library)) ShowItems();
        CanAdjust = Fill.CanAdjust;
        // The grid tool sets it too.
        OnPropertyChanged(nameof(Pattern));
        OnPropertyChanged(nameof(IsAlongRoads));
        var mix = Fill.FullSettings.Mix;
        Status = !CanAdjust ? mix.IsEmpty ? "Tick what to fill with, then draw an outline." : "Draw an outline to fill it."
            : mix.IsEmpty ? "Tick what to fill with."
            : Fill.Result.ReachedLimit ? $"{Fill.Result.Count} objects, the most at once. Use more space or a smaller outline."
            : Fill.Result.Count > 0 ? $"{Fill.Result.Count} {(Fill.Result.Count == 1 ? "object" : "objects")}. You can still change everything."
            : IsAlongRoads ? "Nothing fits. Are there roads in the outline?" : "Nothing fits here.";
    }

    private void ShowItems()
    {
        _shownLibrary = _session.Library;
        Items = [.. _session.Library.Objects.OrderBy(t => t.Category, StringComparer.CurrentCultureIgnoreCase)
            .Where(t => t.Name.Contains(Filter, StringComparison.CurrentCultureIgnoreCase) || t.Category.Contains(Filter, StringComparison.CurrentCultureIgnoreCase))
            .Select(t => new FillItem(t, Fill, () =>
            {
                Fill.Update();
                Refresh();
            }))];
    }

    [RelayCommand] private void Shuffle() => Fill.Shuffle();
}
