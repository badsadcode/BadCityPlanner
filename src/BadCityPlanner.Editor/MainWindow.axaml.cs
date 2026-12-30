using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BadCityPlanner.Editor.ViewModels;

namespace BadCityPlanner.Editor;

public sealed partial class MainWindow : Window, IDialogs
{
    private readonly MainViewModel _model;
    private bool _mayClose;

    // For the XAML previewer.
    public MainWindow() : this(null) { }

    public MainWindow(string? worldFolder)
    {
        InitializeComponent();
        var session = new EditorSession();
        DataContext = _model = new MainViewModel(session, this);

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

    public async Task<string?> PickFolder(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickExportFile(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export as glTF", SuggestedFileName = suggestedName, DefaultExtension = "glb",
            FileTypeChoices = [new FilePickerFileType("Binary glTF") { Patterns = ["*.glb"] }]
        });
        return file?.TryGetLocalPath();
    }

    public async Task<int> Ask(string title, string message, params string[] buttons)
    {
        var dialog = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (var i = 0; i < buttons.Length; i++)
        {
            var index = i;
            var button = new Button
            {
                Content = buttons[i], IsDefault = i == 0, IsCancel = buttons.Length == 1 || buttons[i] == "Cancel", Classes = { i == 0 ? "accent" : "plain" }
            };
            button.Click += (_, _) => dialog.Close(index);
            row.Children.Add(button);
        }
        dialog.Content = new StackPanel
        {
            Margin = new(20), Spacing = 18, MaxWidth = 460,
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, row }
        };
        return await dialog.ShowDialog<int?>(this) ?? -1;
    }
}
