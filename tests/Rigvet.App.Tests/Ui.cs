using Avalonia.Headless;

namespace Rigvet.App.Tests;

/// <summary>
/// Runs test code on the Avalonia headless UI thread. Uses <see cref="HeadlessUnitTestSession"/> directly so the tests
/// work with the repo's xunit.v3 version (Avalonia.Headless.XUnit's own [AvaloniaFact] targets an older xunit.v3).
/// </summary>
internal static class Ui
{
    private static readonly HeadlessUnitTestSession Session =
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(Ui).Assembly);

    public static void Run(Action action) =>
        Session.Dispatch(action, CancellationToken.None).GetAwaiter().GetResult();
}
