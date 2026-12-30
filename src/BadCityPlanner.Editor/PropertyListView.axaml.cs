using Avalonia.Controls;

namespace BadCityPlanner.Editor;

/// <summary>Shows a <see cref="ViewModels.PropertyList"/>.</summary>
public sealed partial class PropertyListView : UserControl
{
    public PropertyListView() => InitializeComponent();

    public string? Heading { get => HeadingText.Text; set => HeadingText.Text = value; }
}
