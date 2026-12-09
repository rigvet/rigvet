using Avalonia;

namespace Rigvet.App;

internal static class Program
{
    /// <summary>Exit code when started with <c>--helper</c> on an OS without a helper.</summary>
    internal const int HelperNotAvailableExitCode = 64;

    // Avalonia configuration; don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called.
    [STAThread]
    public static int Main(string[] args)
    {
        // rigvet.exe --limited: a Full build runs as the store (limited) edition, to preview it. A Limited build ignores it.
        if (args.Any(a => string.Equals(a, "--limited", StringComparison.OrdinalIgnoreCase)))
        {
            Services.AppServices.CurrentEdition = Rigvet.Core.Abstractions.AppEdition.Limited;
        }

        // rigvet.exe --helper --pipe ... : the elevated helper for Format, Flash and system cleanup. No UI; serves one pipe session.
        if (args.Any(a => string.Equals(a, "--helper", StringComparison.OrdinalIgnoreCase)))
        {
            // The store edition has no helper at all, however it was started (docs/limited-edition.md).
            if (Services.AppServices.BuildEdition == Rigvet.Core.Abstractions.AppEdition.Limited)
            {
                return HelperNotAvailableExitCode;
            }

#if RIGVET_WINDOWS
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 0, 6000))
            {
                return Rigvet.Platform.Windows.Helper.WindowsHelper.Run(args, Services.AppServices.AppVersion);
            }
#endif
            return HelperNotAvailableExitCode;
        }

        // rigvet.exe --self-test <report-file>: run every probe headless (used by CI on the published exe).
        var selfTest = Array.FindIndex(args, a => string.Equals(a, SelfTest.Flag, StringComparison.OrdinalIgnoreCase));
        if (selfTest >= 0)
        {
            return SelfTest.Run(selfTest + 1 < args.Length ? args[selfTest + 1] : "rigvet-self-test.txt");
        }

        // rigvet.exe --dry-run: Format, Flash and Cleanup run every check and log every step but write nothing.
        Services.AppServices.DryRun = args.Any(a => string.Equals(a, "--dry-run", StringComparison.OrdinalIgnoreCase));

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            // Software rendering keeps the GPU driver's per-process memory out of the app (RAM budget: < 120 MB).
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .LogToTrace();
}
