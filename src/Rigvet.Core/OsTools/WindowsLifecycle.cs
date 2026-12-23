using Rigvet.Core.Models;

namespace Rigvet.Core.OsTools;

/// <summary>
/// End of security updates per Windows release and servicing channel, from Microsoft's lifecycle pages
/// (learn.microsoft.com/lifecycle, Windows release health). Pure table lookup: no network. Releases newer than the table
/// come out as <see cref="WindowsSupportState.Unknown"/>, never as a guess.
/// </summary>
public static class WindowsLifecycle
{
    /// <summary>Supported, but ending within this many days: <see cref="WindowsSupportState.EndingSoon"/>.</summary>
    public const int EndingSoonDays = 90;

    private sealed record Release(int Build, string Name, DateOnly HomePro, DateOnly EnterpriseEducation, bool Esu = false);

    private sealed record LtscRelease(int Build, string Name, DateOnly End, DateOnly? IotEnd = null);

    // General availability channel. Home/Pro: 24 months (Windows 11) or 18 months; Enterprise/Education: 36 or 30 months.
    private static readonly Release[] Releases =
    [
        new(19041, "2004", new(2021, 12, 14), new(2021, 12, 14)),
        new(19042, "20H2", new(2022, 5, 10), new(2023, 5, 9)),
        new(19043, "21H1", new(2022, 12, 13), new(2022, 12, 13)),
        new(19044, "21H2", new(2023, 6, 13), new(2024, 6, 11)),
        new(19045, "22H2", new(2025, 10, 14), new(2025, 10, 14), Esu: true),
        new(22000, "21H2", new(2023, 10, 10), new(2024, 10, 8)),
        new(22621, "22H2", new(2024, 10, 8), new(2025, 10, 14)),
        new(22631, "23H2", new(2025, 11, 11), new(2026, 11, 10)),
        new(26100, "24H2", new(2026, 10, 13), new(2027, 10, 12)),
        new(26200, "25H2", new(2027, 10, 12), new(2028, 10, 10)),
    ];

    private static readonly LtscRelease[] Ltsc =
    [
        new(14393, "LTSB 2016", new(2026, 10, 13)),
        new(17763, "LTSC 2019", new(2029, 1, 9)),
        new(19044, "LTSC 2021", new(2027, 1, 12), IotEnd: new(2032, 1, 13)),
        new(26100, "LTSC 2024", new(2029, 10, 9), IotEnd: new(2034, 10, 10)),
    ];

    /// <summary>The newest build in the table; anything above is <see cref="WindowsSupportState.Unknown"/>.</summary>
    public static int NewestKnownBuild => Releases[^1].Build;

    /// <summary>Servicing channel from the registry EditionID (Core, Professional, Enterprise, EnterpriseS, ...).</summary>
    public static WindowsServicingChannel Channel(string? editionId)
    {
        if (string.IsNullOrWhiteSpace(editionId))
        {
            return WindowsServicingChannel.Unknown;
        }

        var e = editionId.Trim();
        if (e.Contains("EnterpriseS", StringComparison.OrdinalIgnoreCase))
        {
            return WindowsServicingChannel.Ltsc;
        }

        if (e.StartsWith("Server", StringComparison.OrdinalIgnoreCase))
        {
            return WindowsServicingChannel.Unknown; // Windows Server has its own lifecycle
        }

        // Pro Education and Pro for Workstations follow the Home/Pro schedule.
        if (e.StartsWith("Professional", StringComparison.OrdinalIgnoreCase) || e.StartsWith("Core", StringComparison.OrdinalIgnoreCase)
            || e.StartsWith("Home", StringComparison.OrdinalIgnoreCase) || e.StartsWith("Cloud", StringComparison.OrdinalIgnoreCase))
        {
            return WindowsServicingChannel.HomePro;
        }

        if (e.StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase) || e.StartsWith("Education", StringComparison.OrdinalIgnoreCase)
            || e.StartsWith("IoTEnterprise", StringComparison.OrdinalIgnoreCase))
        {
            return WindowsServicingChannel.EnterpriseEducation;
        }

        return WindowsServicingChannel.Unknown;
    }

    public static WindowsSupport Evaluate(int? build, string? editionId, DateOnly today)
    {
        var channel = Channel(editionId);
        if (build is not { } b || b < 10240)
        {
            return new(WindowsSupportState.Unknown, channel, null, null, false);
        }

        if (channel == WindowsServicingChannel.Ltsc)
        {
            var ltsc = Ltsc.FirstOrDefault(r => r.Build == b);
            if (ltsc is null)
            {
                return new(b > Ltsc[^1].Build ? WindowsSupportState.Unknown : WindowsSupportState.Ended, channel, null, null, false);
            }

            var iot = editionId!.StartsWith("IoT", StringComparison.OrdinalIgnoreCase);
            var end = iot && ltsc.IotEnd is { } iotEnd ? iotEnd : ltsc.End;
            return new(State(end, today), channel, ltsc.Name, end, false);
        }

        var release = Releases.FirstOrDefault(r => r.Build == b);
        if (release is null)
        {
            // Older than the oldest listed release: every one of those has ended. Newer: not known yet.
            var state = b < Releases[0].Build ? WindowsSupportState.Ended : WindowsSupportState.Unknown;
            return new(state, channel, null, null, false);
        }

        if (channel == WindowsServicingChannel.Unknown)
        {
            return new(WindowsSupportState.Unknown, channel, release.Name, null, release.Esu);
        }

        var date = channel == WindowsServicingChannel.EnterpriseEducation ? release.EnterpriseEducation : release.HomePro;
        return new(State(date, today), channel, release.Name, date, release.Esu);
    }

    private static WindowsSupportState State(DateOnly end, DateOnly today) =>
        today > end ? WindowsSupportState.Ended
        : end.DayNumber - today.DayNumber <= EndingSoonDays ? WindowsSupportState.EndingSoon
        : WindowsSupportState.Supported;
}
