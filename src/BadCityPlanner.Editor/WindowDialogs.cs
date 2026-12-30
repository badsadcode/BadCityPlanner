using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using BadCityPlanner.Editor.ViewModels;

namespace BadCityPlanner.Editor;

/// <summary>Dialogs that belong to a window.</summary>
internal sealed class WindowDialogs(Window owner) : IDialogs
{
    public async Task<string?> PickFolder(string title)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public async Task<IReadOnlyList<string>> PickFiles(string title, string kind, string pattern, bool many)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title, AllowMultiple = many, FileTypeFilter = [new FilePickerFileType(kind) { Patterns = [pattern] }]
        });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    public async Task<string?> PickExportFile(string suggestedName)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export as glTF", SuggestedFileName = suggestedName, DefaultExtension = "glb",
            FileTypeChoices = [new FilePickerFileType("Binary glTF") { Patterns = ["*.glb"] }]
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> AskText(string title, string label, string text)
    {
        var box = new TextBox { Text = text, MinWidth = 320 };
        var ok = new Button { Content = "Save", IsDefault = true, IsEnabled = text.Trim().Length > 0, Classes = { "accent" } };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var dialog = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = owner.Background,
            Content = new StackPanel
            {
                Margin = new(20), Spacing = 12,
                Children =
                {
                    new TextBlock { Text = label }, box,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } }
                }
            }
        };
        box.TextChanged += (_, _) => ok.IsEnabled = !string.IsNullOrWhiteSpace(box.Text);
        ok.Click += (_, _) => dialog.Close(box.Text!.Trim());
        cancel.Click += (_, _) => dialog.Close(null);
        dialog.Opened += (_, _) => box.Focus();
        return await dialog.ShowDialog<string?>(owner);
    }

    public Task<BuildingResult?> DesignBuilding(BuildingRequest request) => new BuildingWindow(request).ShowDialog<BuildingResult?>(owner);

    public Task EditLibrary(EditorSession session) => new LibraryWindow(session).ShowDialog(owner);

    public async Task<int> Ask(string title, string message, params string[] buttons)
    {
        var dialog = new Window
        {
            Title = title, SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = owner.Background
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
        return await dialog.ShowDialog<int?>(owner) ?? -1;
    }
}
