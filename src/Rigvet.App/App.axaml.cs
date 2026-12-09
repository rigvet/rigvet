using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Rigvet.App.Services;
using Rigvet.App.Settings;
using Rigvet.App.ViewModels;
using Rigvet.App.Views;

namespace Rigvet.App;

public sealed class App : Application
{
    /// <summary>Composition root override for tests (fake backend, temp settings file). Null = real platform.</summary>
    internal static Func<AppServices>? ServicesFactory { get; set; }

    private AppServices? _services;

    /// <summary>The composition root, created (and settings applied) on first use.</summary>
    public AppServices Services
    {
        get
        {
            if (_services is null)
            {
                _services = ServicesFactory?.Invoke() ?? CreateDefaultServices();
                _services.ApplySettings();
            }

            return _services;
        }
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var main = new MainViewModel(Services);
            var window = new MainWindow { DataContext = main };
            Services.FileSaver = new StorageProviderFileSaver(window);
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) =>
            {
                Services.Tasks.CancelAll(); // the user confirmed (or Windows is shutting down): stop cleanly
                main.Dispose();
            };
            desktop.Exit += (_, _) => Services.Tasks.CancelAll();

            // Leftover installers from earlier in-app updates; local only, in the background, failures ignored.
            _ = Task.Run(() => Rigvet.Core.Updates.UpdateLeftovers.Sweep(Path.GetTempPath(), DateTime.UtcNow));
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static AppServices CreateDefaultServices()
    {
        var store = SettingsStore.CreateDefault();
        var settings = store.Load();
        return new AppServices(AppServices.CreatePlatformBackend(), store, settings);
    }
}
