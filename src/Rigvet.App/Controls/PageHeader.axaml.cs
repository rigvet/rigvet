using Avalonia.Controls;
using Avalonia.Interactivity;
using Rigvet.App.ViewModels;

namespace Rigvet.App.Controls;

/// <summary>Page title with Refresh and Export actions, plus a dismissible notice line (export result or error).</summary>
public sealed partial class PageHeader : UserControl
{
    public PageHeader() => InitializeComponent();

    private void OnExportClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PageViewModel page || sender is not Control anchor)
        {
            return;
        }

        // Built on demand so labels are always in the current language.
        var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var option in page.ExportOptions)
        {
            var item = new MenuItem { Header = option.Label };
            item.Click += async (_, _) => await option.Execute();
            flyout.Items.Add(item);
        }

        flyout.ShowAt(anchor);
    }
}
