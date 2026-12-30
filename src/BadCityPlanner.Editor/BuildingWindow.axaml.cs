using Avalonia.Controls;
using BadCityPlanner.Core.Model;
using BadCityPlanner.Editor.ViewModels;

namespace BadCityPlanner.Editor;

public sealed partial class BuildingWindow : Window
{
    private readonly BuildingViewModel _model;

    // For the XAML previewer.
    public BuildingWindow() : this(new(StandardBuildings.All.First(), 0, true, [])) { }

    public BuildingWindow(BuildingRequest request)
    {
        InitializeComponent();
        DataContext = _model = new BuildingViewModel(request, new WindowDialogs(this));
        Plan.Model = _model;
        _model.Changed += ShowPreview;
        _model.CloseRequested += () => Close(_model.Result);
        Closing += (_, e) =>
        {
            if (_model.IsFinished || !_model.HasChanges) return;
            e.Cancel = true;
            _model.CancelCommand.Execute(null);
        };
        ShowPreview();
    }

    private void ShowPreview()
    {
        var (world, target, distance) = _model.Preview();
        Preview.Show(world, target, distance);
    }
}
