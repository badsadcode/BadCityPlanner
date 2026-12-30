using BadCityPlanner.Core.Editing;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BadCityPlanner.Editor.ViewModels;

/// <summary>The settings of a grid of roads.</summary>
public sealed partial class GridViewModel : ObservableObject
{
    private readonly EditorSession _session;

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _canAdjust, _canShuffle;

    public GridViewModel(EditorSession session)
    {
        _session = session;
        session.Changed += Refresh;
        Refresh();
    }

    private GridTool Grid => _session.Grid;
    private GridSettings Settings => Grid.Settings;

    // Empty boxes keep the last number.
    public decimal? BlockWidth
    {
        get => (decimal)Settings.BlockWidth;
        set { if (value is { } v && v != BlockWidth) Grid.Change(Settings with { BlockWidth = (float)v }); }
    }
    public decimal? BlockDepth
    {
        get => (decimal)Settings.BlockDepth;
        set { if (value is { } v && v != BlockDepth) Grid.Change(Settings with { BlockDepth = (float)v }); }
    }
    public decimal? Turn
    {
        get => (decimal)Settings.Turn;
        set { if (value is { } v && v != Turn) Grid.Change(Settings with { Turn = (float)v }); }
    }
    public decimal? Variation
    {
        get => Math.Round((decimal)Settings.Variation * 100);
        set { if (value is { } v && v != Variation) Grid.Change(Settings with { Variation = (float)(v / 100) }); }
    }
    public bool Border
    {
        get => Settings.Border;
        set { if (value != Border) Grid.Change(Settings with { Border = value }); }
    }
    public bool KeepClear
    {
        get => Settings.KeepClear;
        set { if (value != KeepClear) Grid.Change(Settings with { KeepClear = value }); }
    }

    private void Refresh()
    {
        CanAdjust = Grid.CanAdjust;
        CanShuffle = CanAdjust && Settings.Variation > 0;
        Status = !CanAdjust ? "Draw an outline to get a grid of roads."
            : Grid.Result.TooMany ? "Too many roads. Use larger blocks or a smaller outline."
            : Grid.Result.Count == 0 ? "No blocks fit here."
            : $"{Grid.Result.Count} {(Grid.Result.Count == 1 ? "road" : "roads")}. You can still change everything.";
    }

    [RelayCommand] private void Shuffle() => Grid.Shuffle();
    [RelayCommand] private void FillBlocks() => _session.FillGrid();
}
