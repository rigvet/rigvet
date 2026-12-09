using Avalonia;
using Avalonia.Controls;
using Rigvet.App.ViewModels;

namespace Rigvet.App.Views;

public sealed partial class MainWindow : Window
{
    private MainViewModel? _main;

    public MainWindow() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_main is not null)
        {
            _main.CloseRequested -= OnCloseRequested;
        }

        _main = DataContext as MainViewModel;
        if (_main is not null)
        {
            _main.CloseRequested += OnCloseRequested;
        }
    }

    /// <summary>The user closes the window while tasks run: ask first (the view model shows the prompt).</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!e.IsProgrammatic && e.CloseReason != WindowCloseReason.OSShutdown && _main is { } main && !main.RequestClose())
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // Only the visible page polls: stop polling while minimized.
        if (change.Property == WindowStateProperty && DataContext is MainViewModel main)
        {
            main.SetWindowVisible(WindowState != WindowState.Minimized);
        }
    }
}
