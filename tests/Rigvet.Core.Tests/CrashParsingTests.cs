using Rigvet.Core.Crashes;
using Rigvet.Core.Models;

namespace Rigvet.Core.Tests;

public class CrashParsingTests
{
    internal static string Event(string provider, int id, string time, string eventData) => $"""
        <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
          <System><Provider Name="{provider}" /><EventID>{id}</EventID><TimeCreated SystemTime="{time}" /><Channel>X</Channel></System>
          <EventData>{eventData}</EventData>
        </Event>
        """;

    internal static readonly string BugCheck = Event("Microsoft-Windows-WER-SystemErrorReporting", 1001, "2026-11-01T00:55:00.0000000Z",
        "<Data Name='param1'>0x000000d1 (0x0000000000000000, 0x0000000000000002, 0x0000000000000000, 0xfffff80467eb5b78)</Data><Data Name='param2'>C:\\WINDOWS\\Minidump\\x.dmp</Data>");

    internal static readonly string KernelPower = Event("Microsoft-Windows-Kernel-Power", 41, "2026-11-01T00:51:00.0000000Z",
        "<Data Name='BugcheckCode'>209</Data><Data Name='BugcheckParameter1'>0x0</Data>");

    internal static readonly string PowerLoss = Event("Microsoft-Windows-Kernel-Power", 41, "2026-11-10T08:00:00Z", "<Data Name='BugcheckCode'>0</Data>");

    internal static readonly string Shutdown6008 = Event("EventLog", 6008, "2026-11-10T08:01:00Z", "<Data>1:50:56 AM</Data><Data>11/1/2026</Data>");

    internal static readonly string AppError = Event("Application Error", 1000, "2026-11-20T12:00:00Z",
        "<Data Name='AppName'>Contoso.exe</Data><Data Name='AppVersion'>1.0</Data><Data Name='ModuleName'>ntdll.dll</Data>");

    internal static readonly string AppErrorClassic = Event("Application Error", 1000, "2026-11-21T12:00:00Z",
        "<Data>contoso.exe</Data><Data>1.0</Data><Data>0</Data><Data>unknown</Data>");

    internal static readonly string AppHang = Event("Application Hang", 1002, "2026-11-22T12:00:00Z", "<Data Name='AppName'>Editor.exe</Data>");

    [Fact]
    public void Parses_each_source()
    {
        var bsod = CrashEventParser.Parse(BugCheck)!;
        Assert.Equal(CrashKind.BlueScreen, bsod.Kind);
        Assert.Equal(0xD1u, bsod.BugCheckCode);
        Assert.Equal("0xD1", bsod.Name);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 0, 55, 0, TimeSpan.Zero), bsod.Time);

        var kp = CrashEventParser.Parse(KernelPower)!;
        Assert.Equal(CrashKind.BlueScreen, kp.Kind);
        Assert.Equal(0xD1u, kp.BugCheckCode);

        Assert.Equal(CrashKind.UnexpectedShutdown, CrashEventParser.Parse(PowerLoss)!.Kind);
        Assert.Equal(CrashKind.UnexpectedShutdown, CrashEventParser.Parse(Shutdown6008)!.Kind);

        var app = CrashEventParser.Parse(AppError)!;
        Assert.Equal((CrashKind.AppCrash, "Contoso.exe", "ntdll.dll"), (app.Kind, app.Name, app.Module));

        var classic = CrashEventParser.Parse(AppErrorClassic)!;
        Assert.Equal(("contoso.exe", null), (classic.Name, classic.Module));

        Assert.Equal((CrashKind.AppHang, "Editor.exe"), (CrashEventParser.Parse(AppHang)!.Kind, CrashEventParser.Parse(AppHang)!.Name));
    }

    [Fact]
    public void Ignores_other_events_and_bad_xml()
    {
        Assert.Null(CrashEventParser.Parse(Event("Windows Error Reporting", 1001, "2026-11-01T00:00:00Z", "<Data>BlueScreen</Data>")));
        Assert.Null(CrashEventParser.Parse("<not xml"));
        Assert.Null(CrashEventParser.Parse(Event("Microsoft-Windows-WER-SystemErrorReporting", 1001, "2026-11-01T00:00:00Z", "<Data Name='param1'>garbage</Data>")));
    }

    [Theory]
    [InlineData("0x0000009f (0x3, 0x0)", 0x9Fu)]
    [InlineData("0x00000133", 0x133u)]
    [InlineData("1a", 0x1Au)]
    [InlineData("0x00000000", null)]
    [InlineData("", null)]
    public void Parses_bug_check_param(string text, uint? expected) =>
        Assert.Equal(expected, CrashEventParser.ParseBugCheckParam(text));

    [Fact]
    public void Groups_and_deduplicates_one_restart()
    {
        var events = new[] { BugCheck, KernelPower, PowerLoss, Shutdown6008, AppError, AppErrorClassic, AppHang }
            .Select(CrashEventParser.Parse).OfType<CrashEvent>();

        var r = CrashGrouper.Build(events, 30, truncated: false);

        // Kernel-Power 41 + WER 1001 for the same blue screen → 1; 41 + 6008 for the same power loss → 1.
        Assert.Equal(5, r.EventCount);
        var bsod = Assert.Single(r.Groups, g => g.Kind == CrashKind.BlueScreen);
        Assert.Equal((1, "DRIVER_IRQL_NOT_LESS_OR_EQUAL"), (bsod.Count, bsod.BugCheckName));
        Assert.NotNull(bsod.Explanation);
        Assert.Single(r.Groups, g => g.Kind == CrashKind.UnexpectedShutdown);

        // App names group case-insensitively; modules are collected.
        var app = Assert.Single(r.Groups, g => g.Kind == CrashKind.AppCrash);
        Assert.Equal(2, app.Count);
        Assert.Equal(["ntdll.dll"], app.Modules);

        // System groups first, then apps by most recent.
        Assert.Equal([CrashKind.UnexpectedShutdown, CrashKind.BlueScreen, CrashKind.AppHang, CrashKind.AppCrash], r.Groups.Select(g => g.Kind));
    }

    [Fact]
    public void Separate_incidents_are_counted_separately()
    {
        var t = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var events = new[]
        {
            new CrashEvent(CrashKind.BlueScreen, t, "0x9F", 0x9F),
            new CrashEvent(CrashKind.BlueScreen, t.AddHours(2), "0x9F", 0x9F),
            new CrashEvent(CrashKind.UnexpectedShutdown, t.AddHours(2).AddMinutes(1), null),
        };

        var g = Assert.Single(CrashGrouper.Build(events, 30, false).Groups);
        Assert.Equal(2, g.Count);
        Assert.Equal(t.AddHours(2), g.LastSeen);
    }

    [Fact]
    public void Known_bug_check_codes_have_names_and_explanations()
    {
        Assert.True(BugCheckCodes.Codes.Count >= 15);
        foreach (var code in new uint[] { 0x9F, 0x133, 0x50, 0x1E, 0x3B, 0xA, 0xD1, 0x124, 0xEF, 0x7E, 0x139, 0x1A, 0x19, 0xC2, 0x9C })
        {
            var info = BugCheckCodes.Lookup(code);
            Assert.NotNull(info);
            Assert.False(string.IsNullOrWhiteSpace(info.Explanation));
        }

        Assert.Equal("0x124", BugCheckCodes.Format(0x124));
        Assert.Null(BugCheckCodes.Lookup(0x1234));
    }

    [Fact]
    public void Query_covers_both_logs()
    {
        Assert.Contains("EventID=41", CrashEventParser.Query(CrashEventParser.SystemLog, 30), StringComparison.Ordinal);
        Assert.Contains("'Application Hang'", CrashEventParser.Query(CrashEventParser.ApplicationLog, 30), StringComparison.Ordinal);
        Assert.Contains("<= 2592000000", CrashEventParser.Query(CrashEventParser.ApplicationLog, 30), StringComparison.Ordinal);
    }
}
