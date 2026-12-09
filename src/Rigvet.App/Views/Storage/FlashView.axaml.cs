using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Rigvet.App.Localization;
using Rigvet.App.ViewModels.Storage;

namespace Rigvet.App.Views.Storage;

public sealed partial class FlashView : UserControl
{
    public FlashView() => InitializeComponent();

    /// <summary>Opens the system file picker and hands the local path to the view model.</summary>
    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not FlashViewModel vm || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        try
        {
            var l = Localizer.Instance;
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = l["Flash_PickerTitle"],
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(l["Flash_PickerFilter"])
                    {
                        Patterns = ["*.img", "*.iso", "*.raw", "*.bin", "*.dd", "*.gz", "*.zip"],
                    },
                    FilePickerFileTypes.All,
                ],
            });
            if (files.Count == 0)
            {
                return;
            }

            if (files[0].TryGetLocalPath() is { } path)
            {
                await vm.SetImageAsync(path);
            }
            else
            {
                vm.SetImageNotLocal();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            vm.SetImageNotLocal();
        }
    }
}
