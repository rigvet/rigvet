using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Rigvet.App.ViewModels;
using Rigvet.App.ViewModels.Storage;
using Rigvet.App.Views;
using Rigvet.App.Views.Storage;

namespace Rigvet.App;

/// <summary>Maps page view models to views with a plain switch: no reflection, trim-safe.</summary>
public sealed class ViewLocator : IDataTemplate
{
    public Control? Build(object? param) => param switch
    {
        DashboardViewModel => new DashboardView(),
        BatteryViewModel => new BatteryView(),
        CardsPageViewModel => new CardsPageView(),
        StorageViewModel => new StorageView(),
        PortsViewModel => new PortsView(),
        ToolPageViewModel => new ToolPageView(),
        HomeViewModel => new HomeView(),
        DeviceCheckViewModel => new DeviceCheckView(),
        SpeedTestViewModel => new SpeedTestView(),
        NetToolViewModel => new NetToolView(),
        TemperaturesViewModel => new TemperaturesView(),
        DisplaysViewModel => new DisplaysView(),
        StartupViewModel => new StartupView(),
        CrashesViewModel => new CrashesView(),
        WiFiViewModel => new WiFiView(),
        AuditLogViewModel => new AuditLogView(),
        HistoryViewModel => new HistoryView(),
        BenchmarkViewModel => new BenchmarkView(),
        FormatViewModel => new FormatView(),
        FlashViewModel => new FlashView(),
        CleanupViewModel => new CleanupView(),
        _ => new TextBlock { Text = param?.GetType().Name },
    };

    public bool Match(object? data) => data is PageViewModel;
}
