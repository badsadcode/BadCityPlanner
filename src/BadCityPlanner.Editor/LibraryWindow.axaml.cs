using Avalonia.Controls;
using BadCityPlanner.Editor.ViewModels;

namespace BadCityPlanner.Editor;

public sealed partial class LibraryWindow : Window
{
    private readonly LibraryViewModel _model;

    // For the XAML previewer.
    public LibraryWindow() : this(new EditorSession()) { }

    public LibraryWindow(EditorSession session)
    {
        InitializeComponent();
        DataContext = _model = new LibraryViewModel(session, new WindowDialogs(this));
        _model.PreviewChanged += ShowPreview;
        _model.CloseRequested += Close;
        TypeList.SelectionChanged += (_, _) =>
        {
            if (TypeList.SelectedItem is { } item) TypeList.ScrollIntoView(item);
        };
        ShowPreview();
    }

    private void ShowPreview()
    {
        var preview = _model.Preview();
        Preview.IsVisible = preview is not null;
        if (preview is var (world, target, distance)) Preview.Show(world, target, distance);
    }
}
