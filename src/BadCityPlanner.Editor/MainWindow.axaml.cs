using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BadCityPlanner.Editor.ViewModels;

namespace BadCityPlanner.Editor;

public sealed partial class MainWindow : Window
{
    private readonly MainViewModel _model;
    private bool _mayClose;

    // For the XAML previewer.
    public MainWindow() : this(null) { }

    public MainWindow(string? worldFolder)
    {
        InitializeComponent();
        var session = new EditorSession();
        DataContext = _model = new MainViewModel(session, new WindowDialogs(this));

        Map.Attach(session);
        Map.CursorMoved += _model.ShowCursor;
        Map.ViewModeChanged += () => (Map.Camera.TopDown ? View2D : View3D).IsChecked = true;
        View2D.IsCheckedChanged += (_, _) => Map.SetTopDown(View2D.IsChecked == true);
        GridToggle.IsCheckedChanged += (_, _) => Map.ShowGrid = GridToggle.IsChecked == true;
        session.Opened += () => Map.Focus();
        // After picking a tool, its shortcuts and Esc should work right away.
        ToolList.SelectionChanged += (_, _) => Map.Focus();
        session.NoteCreated += () => Dispatcher.UIThread.Post(
            () => FieldList.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus(), DispatcherPriority.Background);

        Opened += async (_, _) =>
        {
            Map.Focus();
            if (worldFolder is not null) await _model.Load(worldFolder);
        };
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_mayClose || !_model.Session.History.HasUnsavedChanges) return;
        e.Cancel = true;
        if (!await _model.MayDiscard()) return;
        _mayClose = true;
        Close();
    }
}
