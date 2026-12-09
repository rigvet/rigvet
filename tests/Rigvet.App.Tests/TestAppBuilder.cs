using Avalonia;
using Avalonia.Headless;
using Rigvet.App.Services;
using Rigvet.App.Settings;
using Rigvet.App.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace Rigvet.App.Tests;

public static class TestAppBuilder
{
    internal static FakeBackend Backend { get; } = new();

    internal static string SettingsPath { get; } =
        Path.Combine(Path.GetTempPath(), "rigvet-tests", $"settings-{Environment.ProcessId}.json");

    public static AppBuilder BuildAvaloniaApp()
    {
        App.ServicesFactory = () =>
        {
            var store = new SettingsStore(SettingsPath);
            return new AppServices(Backend, store, new AppSettings());
        };

        return AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }

    internal static AppServices Services => ((App)Application.Current!).Services;
}
