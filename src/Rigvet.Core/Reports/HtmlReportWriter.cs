using System.Globalization;
using System.Net;
using System.Text;
using Rigvet.Core.Models;

namespace Rigvet.Core.Reports;

/// <summary>
/// Builds self-contained HTML reports: inline CSS only, no scripts, no external resources, every value HTML-encoded.
/// One dedicated renderer per model type (no reflection). Numbers use the invariant culture.
/// </summary>
internal static class HtmlReportWriter
{
    internal const string FooterText = "Generated locally by Rigvet. This file was not uploaded anywhere.";

    private const string Dash = "-";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ---------------------------------------------------------------- entry points

    public static string Single<T>(ReportEnvelope<T> envelope) where T : class
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var title = TitleFor(envelope.Data);
        var sb = new StringBuilder(16 * 1024);
        BeginDocument(sb, title + " report");
        Header(sb, title + " report", envelope.AppVersion, envelope.MachineName, envelope.Os, envelope.OsVersion, envelope.CapturedAt);
        sb.Append("<section>");
        RenderData(sb, envelope.Data);
        sb.Append("</section>");
        EndDocument(sb);
        return sb.ToString();
    }

    public static string Full(FullSystemReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var sb = new StringBuilder(64 * 1024);
        BeginDocument(sb, "System report");
        Header(sb, "System report", report.AppVersion, report.MachineName, report.Os, report.OsVersion, report.CapturedAt);

        Contents(sb, report);
        Section(sb, "battery", "Battery", report.Battery, (s, d) => Battery(s, d));
        Section(sb, "cpu", "Processor", report.Cpu, (s, d) => Cpu(s, d));
        Section(sb, "gpu", "Graphics", report.Gpu, (s, d) => Gpu(s, d));
        Section(sb, "memory", "Memory", report.Memory, (s, d) => Memory(s, d));
        Section(sb, "disks", "Disks", report.Disks, (s, d) => Disks(s, d));
        Section(sb, "smart", "Drive health (SMART)", report.Smart, (s, d) => Smart(s, d));
        Section(sb, "usb", "USB ports", report.Usb, (s, d) => Usb(s, d));
        Section(sb, "net", "Network ports", report.NetPorts, (s, d) => NetPorts(s, d));

        EndDocument(sb);
        return sb.ToString();
    }

    private static void Contents(StringBuilder sb, FullSystemReport r)
    {
        sb.Append("<nav class=\"summary\"><h2>Summary</h2><ul>");
        Item(sb, "battery", "Battery", r.Battery.Status);
        Item(sb, "cpu", "Processor", r.Cpu.Status);
        Item(sb, "gpu", "Graphics", r.Gpu.Status);
        Item(sb, "memory", "Memory", r.Memory.Status);
        Item(sb, "disks", "Disks", r.Disks.Status);
        Item(sb, "smart", "Drive health (SMART)", r.Smart.Status);
        Item(sb, "usb", "USB ports", r.Usb.Status);
        Item(sb, "net", "Network ports", r.NetPorts.Status);
        sb.Append("</ul></nav>");

        static void Item(StringBuilder sb, string id, string title, ProbeStatus status)
        {
            sb.Append("<li><a href=\"#").Append(id).Append("\">").Append(E(title)).Append("</a> ")
              .Append(Badge(StatusLabel(status), status == ProbeStatus.Ok ? "ok" : status == ProbeStatus.Error ? "danger" : "muted"))
              .Append("</li>");
        }
    }

    private static void Section<T>(StringBuilder sb, string id, string title, ProbeResult<T> result, Action<StringBuilder, T> render)
        where T : class
    {
        sb.Append("<section id=\"").Append(id).Append("\"><h2>").Append(E(title)).Append("</h2>");
        if (result.Status == ProbeStatus.Ok && result.Data is { } data)
        {
            render(sb, data);
            if (!string.IsNullOrWhiteSpace(result.Message))
            {
                sb.Append("<p class=\"note\">").Append(E(result.Message)).Append("</p>");
            }
        }
        else
        {
            var kind = result.Status == ProbeStatus.Error ? "danger" : result.Status == ProbeStatus.Ok ? "warn" : "muted";
            sb.Append("<div class=\"status status-").Append(kind).Append("\">")
              .Append(Badge(result.Status == ProbeStatus.Ok ? "No data" : StatusLabel(result.Status), kind));
            if (!string.IsNullOrWhiteSpace(result.Message))
            {
                sb.Append(" <span>").Append(E(result.Message)).Append("</span>");
            }

            sb.Append("</div>");
        }

        sb.Append("</section>");
    }

    private static string TitleFor(object data) => data switch
    {
        BatteryReport => "Battery",
        CpuReport => "Processor",
        GpuReport => "GPU",
        MemoryReport => "Memory",
        DiskReport => "Disk",
        SmartReport => "Drive health (SMART)",
        UsbReport => "USB port",
        NetPortReport => "Network port",
        BenchmarkReport => "Disk benchmark",
        Rigvet.Core.DeviceCheck.DeviceCheckReport => "Device check",
        _ => throw new NotSupportedException($"No HTML renderer for {data.GetType().Name}."),
    };

    private static void RenderData(StringBuilder sb, object data)
    {
        switch (data)
        {
            case BatteryReport b: Battery(sb, b); break;
            case CpuReport c: Cpu(sb, c); break;
            case GpuReport g: Gpu(sb, g); break;
            case MemoryReport m: Memory(sb, m); break;
            case DiskReport d: Disks(sb, d); break;
            case SmartReport s: Smart(sb, s); break;
            case UsbReport u: Usb(sb, u); break;
            case NetPortReport n: NetPorts(sb, n); break;
            case BenchmarkReport b: Benchmark(sb, b); break;
            case Rigvet.Core.DeviceCheck.DeviceCheckReport c: DeviceCheck(sb, c); break;
            default: throw new NotSupportedException($"No HTML renderer for {data.GetType().Name}.");
        }
    }

    // ---------------------------------------------------------------- renderers

    private static void Battery(StringBuilder sb, BatteryReport report)
    {
        if (report.Batteries.Count == 0)
        {
            Empty(sb, "No battery found.");
            return;
        }

        foreach (var b in report.Batteries)
        {
            var health = b.HealthPercent;
            var healthHtml = health is null ? E(null)
                : Badge(Pct(health)!, health < 50 ? "danger" : health < 80 ? "warn" : "ok");
            Card(sb, b.Name, null,
            [
                ("Manufacturer", E(b.Manufacturer)),
                ("Serial number", E(b.SerialNumber)),
                ("Chemistry", E(b.Chemistry)),
                ("Design capacity", E(MWh(b.DesignCapacityMWh))),
                ("Full charge capacity", E(MWh(b.FullChargeCapacityMWh))),
                ("Health (full charge vs design)", healthHtml),
                ("Cycle count", E(Num(b.CycleCount))),
                ("Charge", E(b.ChargePercent is { } c ? c.ToString(Inv) + " %" : null)),
                ("Charging", E(YesNo(b.IsCharging))),
                ("On AC power", E(YesNo(b.IsOnAcPower))),
            ]);
        }
    }

    private static void Cpu(StringBuilder sb, CpuReport report)
    {
        if (report.Processors.Count == 0)
        {
            Empty(sb, "No processor information reported.");
            return;
        }

        foreach (var c in report.Processors)
        {
            Card(sb, c.Name, null,
            [
                ("Manufacturer", E(c.Manufacturer)),
                ("Architecture", E(c.Architecture)),
                ("Physical cores", E(Num(c.PhysicalCores))),
                ("Logical processors", E(Num(c.LogicalProcessors))),
                ("Base clock", E(MHz(c.BaseClockMHz))),
                ("Current clock", E(MHz(c.CurrentClockMHz))),
                ("L2 cache", E(Bytes(c.L2CacheBytes))),
                ("L3 cache", E(Bytes(c.L3CacheBytes))),
                ("Socket", E(c.Socket)),
                ("Virtualization enabled", E(YesNo(c.VirtualizationEnabled))),
                ("Load at capture", E(Pct(c.LoadPercent))),
                ("Performance vs base clock", E(Pct(c.PerformancePercent))),
            ]);
        }
    }

    private static void Gpu(StringBuilder sb, GpuReport report)
    {
        if (report.Adapters.Count == 0)
        {
            Empty(sb, "No display adapter reported.");
            return;
        }

        foreach (var g in report.Adapters)
        {
            string? resolution = g.HorizontalResolution is { } w && g.VerticalResolution is { } h
                ? string.Create(Inv, $"{w} × {h}") + (g.RefreshRateHz is { } hz ? string.Create(Inv, $" @ {hz} Hz") : "")
                : null;
            var resets = g.DriverResetsLast30Days is { } r
                ? Badge(r.ToString(Inv), r > 0 ? "warn" : "ok")
                : E(null);
            Card(sb, g.Name, null,
            [
                ("Vendor", E(g.Vendor)),
                ("Driver version", E(g.DriverVersion)),
                ("Driver date", E(g.DriverDate?.ToString("yyyy-MM-dd", Inv))),
                ("Video memory", E(Bytes(g.VramBytes))),
                ("Current mode", E(resolution)),
                ("3D/compute load", E(Pct(g.LoadPercent))),
                ("Driver resets (last 30 days)", resets),
                ("Status", E(g.Status)),
            ]);
        }
    }

    private static void Memory(StringBuilder sb, MemoryReport m)
    {
        string? used = m.AvailableBytes is { } avail && m.TotalBytes > 0
            ? Pct(Math.Round((m.TotalBytes - avail) * 100.0 / m.TotalBytes, 1))
            : null;
        KeyValues(sb,
        [
            ("Installed", E(Bytes(m.TotalBytes))),
            ("Available", E(Bytes(m.AvailableBytes))),
            ("In use", E(used)),
            ("Slots", E(m.SlotsTotal is { } slots ? string.Create(Inv, $"{m.Modules.Count} used of {slots}") : null)),
        ]);

        sb.Append("<h3>Modules</h3>");
        if (m.Modules.Count == 0)
        {
            Empty(sb, "No per-module information reported.");
            return;
        }

        Table(sb,
            ["Slot", "Bank", "Capacity", "Type", "Form factor", "Rated speed", "Running at", "Manufacturer", "Part number", "Serial"],
            m.Modules.Select(x => new[]
            {
                E(x.Slot), E(x.BankLabel), E(Bytes(x.CapacityBytes)), E(x.MemoryType), E(x.FormFactor),
                E(MTs(x.SpeedMTs)),
                x.ConfiguredSpeedMTs is { } cfg && x.SpeedMTs is { } rated && cfg < rated
                    ? Badge(MTs(cfg)!, "warn")
                    : E(MTs(x.ConfiguredSpeedMTs)),
                E(x.Manufacturer), E(x.PartNumber), E(x.SerialNumber),
            }), numericColumns: [2, 5, 6]);
    }

    private static void Disks(StringBuilder sb, DiskReport report)
    {
        if (report.Disks.Count == 0)
        {
            Empty(sb, "No disks reported.");
            return;
        }

        Table(sb,
            ["#", "Model", "Serial", "Firmware", "Size", "Bus", "Media", "Partition style", "Flags", "OS health"],
            report.Disks.Select(d => new[]
            {
                E(d.Number.ToString(Inv)), E(d.Model), E(d.SerialNumber), E(d.FirmwareVersion), E(Bytes(d.SizeBytes)),
                E(BusLabel(d.BusType)), E(MediaLabel(d.MediaType)), E(d.PartitionStyle), DiskFlags(d), HealthText(d.HealthStatus),
            }), numericColumns: [0, 4]);

        var volumes = report.Disks.SelectMany(d => d.Volumes.Select(v => (Disk: d.Number, Volume: v))).ToList();
        sb.Append("<h3>Volumes</h3>");
        if (volumes.Count == 0)
        {
            Empty(sb, "No volumes reported.");
            return;
        }

        Table(sb,
            ["Disk", "Drive", "Label", "File system", "Size", "Free", "Used", "OS health"],
            volumes.Select(x =>
            {
                var v = x.Volume;
                string? usedPct = v.SizeBytes is > 0 && v.FreeBytes is { } free
                    ? Pct(Math.Round((v.SizeBytes.Value - free) * 100.0 / v.SizeBytes.Value, 1))
                    : null;
                return new[]
                {
                    E(x.Disk.ToString(Inv)), E(v.DriveLetter), E(v.Label), E(v.FileSystem), E(Bytes(v.SizeBytes)),
                    E(Bytes(v.FreeBytes)), E(usedPct), HealthText(v.HealthStatus),
                };
            }), numericColumns: [0, 4, 5, 6]);
    }

    private static void Smart(StringBuilder sb, SmartReport report)
    {
        if (report.Disks.Count == 0)
        {
            Empty(sb, "No drives with SMART data found.");
            return;
        }

        foreach (var d in report.Disks)
        {
            var title = d.DiskNumber is { } n ? string.Create(Inv, $"Disk {n}: {d.Model}") : d.Model;
            (string Label, string ValueHtml)[] rows =
            [
                ("Serial number", E(d.SerialNumber)),
                ("Temperature", E(d.TemperatureCelsius is { } t ? t.ToString(Inv) + " °C" : null)),
                ("Power-on hours", E(Num(d.PowerOnHours))),
                ("Power cycles", E(Num(d.PowerCycles))),
                ("Wear (percentage used)", d.PercentageUsed is { } pu
                    ? Badge(pu.ToString(Inv) + " %", pu >= 90 ? "warn" : "ok")
                    : E(null)),
                ("Media errors", CountBadge(d.MediaErrors)),
                ("Reallocated sectors", CountBadge(d.ReallocatedSectors)),
                ("Pending sectors", CountBadge(d.PendingSectors)),
                ("Uncorrected read errors", CountBadge(d.ReadErrorsTotal)),
                ("Uncorrected write errors", CountBadge(d.WriteErrorsTotal)),
                ("Source", E(SourceLabel(d.Source))),
            ];

            // Drives without SMART data (e.g. behind a USB bridge) would otherwise show a long list of dashes.
            Card(sb, title, VerdictBadge(d.Verdict), rows.Where(r => r.Label == "Serial number" || r.ValueHtml != Dash).ToArray(),
            note: d.Note,
            after: d.Attributes.Count == 0 ? null : s =>
            {
                s.Append("<details><summary>SMART attributes (").Append(d.Attributes.Count.ToString(Inv)).Append(")</summary>");
                Table(s,
                    ["ID", "Attribute", "Value", "Worst", "Threshold", "Raw", "Status"],
                    d.Attributes.Select(a => new[]
                    {
                        E(a.Id.ToString(Inv)), E(a.Name.Replace('_', ' ')), E(Num(a.Value)), E(Num(a.Worst)), E(Num(a.Threshold)),
                        E(a.Raw), a.FailingNow ? Badge("Failing now", "danger") : Badge("OK", "ok"),
                    }), numericColumns: [0, 2, 3, 4],
                    rowClass: i => d.Attributes[i].FailingNow ? "row-danger" : null);
                s.Append("</details>");
            });
        }
    }

    private static void Usb(StringBuilder sb, UsbReport report)
    {
        sb.Append("<h3>Controllers</h3>");
        if (report.Controllers.Count == 0)
        {
            Empty(sb, "No USB controllers reported.");
        }
        else
        {
            Table(sb, ["Name", "Manufacturer", "Device ID"],
                report.Controllers.Select(c => new[] { E(c.Name), E(c.Manufacturer), Mono(c.DeviceId) }));
        }

        sb.Append("<h3>Devices</h3>");
        if (report.Devices.Count == 0)
        {
            Empty(sb, "No USB devices reported.");
            return;
        }

        sb.Append("<p class=\"muted\">Link speed is what the port negotiated. No OS can read the capability of the cable itself.</p>");
        Table(sb,
            ["Name", "Manufacturer", "VID/PID", "Class", "Hub / port", "Link speed", "Device supports", "Status"],
            report.Devices.Select(d => new[]
            {
                E(d.Name), E(d.Manufacturer), Mono(d.VendorProductId), E(d.DeviceClass),
                E(JoinHubPort(d.HubName, d.PortNumber)),
                d.IsLinkSlowerThanDevice ? Badge(SpeedLabel(d.LinkSpeed), "warn") + " <span class=\"muted\">slower than the device supports</span>" : E(SpeedLabel(d.LinkSpeed)),
                E(d.MaxSupportedSpeed is { } max ? SpeedLabel(max) : null),
                E(d.Status),
            }));
    }

    private static void NetPorts(StringBuilder sb, NetPortReport report)
    {
        if (!report.IncludesAllUsersProcesses)
        {
            sb.Append("<p class=\"muted\">Process names are only shown for the current user's processes. Run with administrator rights to see all.</p>");
        }

        if (report.Endpoints.Count == 0)
        {
            Empty(sb, "No open network ports reported.");
            return;
        }

        var listening = report.Endpoints.Count(e => e.Protocol == NetProtocol.Udp || string.Equals(e.State, "Listen", StringComparison.OrdinalIgnoreCase));
        sb.Append("<p class=\"muted\">").Append(report.Endpoints.Count.ToString(Inv)).Append(" endpoints, ")
          .Append(listening.ToString(Inv)).Append(" listening (TCP Listen or UDP).</p>");

        var rows = report.Endpoints
            .OrderBy(e => e.Protocol)
            .ThenBy(e => string.Equals(e.State, "Listen", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(e => e.LocalPort)
            .Select(e => new[]
            {
                E(e.Protocol.ToString().ToUpperInvariant()),
                Mono(Endpoint(e.LocalAddress, e.LocalPort)),
                Mono(e.RemoteAddress is null ? null : Endpoint(e.RemoteAddress, e.RemotePort)),
                E(e.State),
                E(Num(e.ProcessId)),
                E(e.ProcessName),
            });
        Table(sb, ["Protocol", "Local", "Remote", "State", "PID", "Process"], rows, numericColumns: [4]);
    }

    // ---------------------------------------------------------------- device check

    private static void DeviceCheck(StringBuilder sb, Rigvet.Core.DeviceCheck.DeviceCheckReport report)
    {
        var s = report.Summary;
        Card(sb, "Summary", null,
        [
            ("Good", Badge(s.Good.ToString(Inv), "ok")),
            ("Attention", Badge(s.Attention.ToString(Inv), s.Attention > 0 ? "warn" : "muted")),
            ("Problem", Badge(s.Problem.ToString(Inv), s.Problem > 0 ? "danger" : "muted")),
            ("Not available", E(s.NotAvailable.ToString(Inv))),
            ("Needs administrator rights", E(s.NeedsElevation.ToString(Inv))),
            ("Started", E(report.StartedAt.ToString("yyyy-MM-dd HH:mm", Inv))),
            ("Duration", E(report.DurationSeconds.ToString("0", Inv) + " s")),
        ], note: report.SerialNumbersHidden ? "Serial numbers are hidden in this copy." : null, after: b =>
        {
            if (s.TopIssues.Count > 0)
            {
                b.Append("<h3>Top issues</h3><ul>");
                foreach (var issue in s.TopIssues)
                {
                    b.Append("<li>").Append(E(issue)).Append("</li>");
                }

                b.Append("</ul>");
            }
        });

        foreach (var group in report.Items.GroupBy(i => i.Category))
        {
            sb.Append("<h3>").Append(E(CategoryLabel(group.Key))).Append("</h3>");
            Table(sb, ["Check", "Value", "Result", "Why"],
                group.Select(i => new[]
                {
                    E(i.Subject is null ? i.Name : i.Name + " - " + i.Subject), E(i.Value), CheckBadge(i.Verdict), E(i.Explanation),
                }));
        }

        if (report.CpuLoad is { Samples.Count: > 0 } load)
        {
            sb.Append("<h3>CPU load test samples</h3>");
            Table(sb, ["Seconds", "Load %", "Clock % of base", "Temperature °C"],
                load.Samples.Select(x => new[]
                {
                    E(x.Seconds.ToString("0.#", Inv)), E(x.LoadPercent?.ToString("0", Inv)), E(x.PerformancePercent?.ToString("0", Inv)),
                    E(x.TemperatureCelsius?.ToString("0.#", Inv)),
                }), numericColumns: [0, 1, 2, 3]);
        }

        static string CheckBadge(Rigvet.Core.DeviceCheck.CheckVerdict v) => v switch
        {
            Rigvet.Core.DeviceCheck.CheckVerdict.Good => Badge("Good", "ok"),
            Rigvet.Core.DeviceCheck.CheckVerdict.Attention => Badge("Attention", "warn"),
            Rigvet.Core.DeviceCheck.CheckVerdict.Problem => Badge("Problem", "danger"),
            Rigvet.Core.DeviceCheck.CheckVerdict.Info => Badge("Info", "accent"),
            Rigvet.Core.DeviceCheck.CheckVerdict.NeedsElevation => Badge("Needs administrator rights", "muted"),
            _ => Badge("Not available", "muted"),
        };

        static string CategoryLabel(Rigvet.Core.DeviceCheck.CheckCategory c) => c switch
        {
            Rigvet.Core.DeviceCheck.CheckCategory.Overview => "Overview and specs",
            Rigvet.Core.DeviceCheck.CheckCategory.Manual => "Checks done by hand",
            _ => c.ToString(),
        };
    }

    // ---------------------------------------------------------------- building blocks

    private static void Benchmark(StringBuilder sb, BenchmarkReport report)
    {
        var v = report.Volume;
        var o = report.Options;
        Card(sb, "Volume " + v.DriveLetter + ":", null,
        [
            ("Label", E(v.Label)),
            ("File system", E(v.FileSystem)),
            ("Size", E(Bytes(v.SizeBytes))),
            ("Disk", E(v.DiskNumber?.ToString(Inv))),
            ("Disk model", E(v.DiskModel)),
            ("Bus", E(v.DiskBusType is { } bus ? BusLabel(bus) : null)),
            ("Test file size", E(Bytes(o.TestSizeBytes))),
            ("Passes", E(o.Passes.ToString(Inv))),
            ("Pass duration", E(o.PassDurationSeconds.ToString("0.###", Inv) + " s")),
            ("Score", E(o.Score == Rigvet.Core.Benchmark.BenchmarkScore.Best ? "Best pass" : "Median pass")),
        ], note: "Speeds in decimal MB/s (1 MB = 1,000,000 bytes). Written to a temporary file that was deleted afterwards.");

        if (report.Tests.Count == 0)
        {
            Empty(sb, "No test results.");
            return;
        }

        Table(sb,
            ["Test", "Read MB/s", "Write MB/s", "Read IOPS", "Write IOPS"],
            report.Tests.Select(t => new[]
            {
                Mono(t.Name), E(Rate(t.ReadMBps, "N2")), E(Rate(t.WriteMBps, "N2")), E(Rate(t.ReadIops, "N0")), E(Rate(t.WriteIops, "N0")),
            }), numericColumns: [1, 2, 3, 4]);

        static string? Rate(double? value, string format) => value?.ToString(format, Inv);
    }

    private static void Card(StringBuilder sb, string title, string? titleBadgeHtml, (string Label, string ValueHtml)[] rows,
        string? note = null, Action<StringBuilder>? after = null)
    {
        sb.Append("<div class=\"card\"><h3>").Append(E(title));
        if (titleBadgeHtml is not null)
        {
            sb.Append(' ').Append(titleBadgeHtml);
        }

        sb.Append("</h3>");
        KeyValues(sb, rows);
        if (!string.IsNullOrWhiteSpace(note))
        {
            sb.Append("<p class=\"note\">").Append(E(note)).Append("</p>");
        }

        after?.Invoke(sb);
        sb.Append("</div>");
    }

    private static void KeyValues(StringBuilder sb, (string Label, string ValueHtml)[] rows)
    {
        sb.Append("<table class=\"kv\"><tbody>");
        foreach (var (label, value) in rows)
        {
            sb.Append("<tr><th scope=\"row\">").Append(E(label)).Append("</th><td>").Append(value).Append("</td></tr>");
        }

        sb.Append("</tbody></table>");
    }

    private static void Table(StringBuilder sb, string[] headers, IEnumerable<string[]> rows,
        int[]? numericColumns = null, Func<int, string?>? rowClass = null)
    {
        numericColumns ??= [];
        sb.Append("<div class=\"scroll\"><table class=\"grid\"><thead><tr>");
        for (var i = 0; i < headers.Length; i++)
        {
            sb.Append(numericColumns.Contains(i) ? "<th scope=\"col\" class=\"num\">" : "<th scope=\"col\">").Append(E(headers[i])).Append("</th>");
        }

        sb.Append("</tr></thead><tbody>");
        var index = 0;
        foreach (var row in rows)
        {
            var cls = rowClass?.Invoke(index);
            sb.Append(cls is null ? "<tr>" : "<tr class=\"" + cls + "\">");
            for (var i = 0; i < row.Length; i++)
            {
                sb.Append(numericColumns.Contains(i) ? "<td class=\"num\">" : "<td>").Append(row[i]).Append("</td>");
            }

            sb.Append("</tr>");
            index++;
        }

        sb.Append("</tbody></table></div>");
    }

    private static void Empty(StringBuilder sb, string text) => sb.Append("<p class=\"empty\">").Append(E(text)).Append("</p>");

    private static string Badge(string text, string kind) => "<span class=\"badge " + kind + "\">" + E(text) + "</span>";

    private static string Mono(string? text) => text is null ? E(null) : "<code>" + E(text) + "</code>";

    private static string CountBadge(long? count) => count switch
    {
        null => E(null),
        > 0 => Badge(Num(count)!, "warn"),
        _ => E(Num(count)),
    };

    private static string VerdictBadge(HealthVerdict v) => v switch
    {
        HealthVerdict.Healthy => Badge("Healthy", "ok"),
        HealthVerdict.Warning => Badge("Warning", "warn"),
        HealthVerdict.Failing => Badge("Failing", "danger"),
        HealthVerdict.NotAvailableThroughAdapter => Badge("Health not available through this adapter", "muted"),
        _ => Badge("Unknown", "muted"),
    };

    private static string HealthText(string? health) => health switch
    {
        null => E(null),
        _ when health.Equals("Healthy", StringComparison.OrdinalIgnoreCase) || health.Equals("OK", StringComparison.OrdinalIgnoreCase)
            => Badge(health, "ok"),
        _ when health.Equals("Unhealthy", StringComparison.OrdinalIgnoreCase) || health.Contains("fail", StringComparison.OrdinalIgnoreCase)
            => Badge(health, "danger"),
        _ when health.Equals("Warning", StringComparison.OrdinalIgnoreCase) => Badge(health, "warn"),
        _ => E(health),
    };

    private static string DiskFlags(DiskInfo d)
    {
        var flags = new List<string>();
        if (d.IsSystem) flags.Add(Badge("System", "accent"));
        if (d.IsBoot) flags.Add(Badge("Boot", "accent"));
        if (d.IsRemovable) flags.Add(Badge("Removable", "muted"));
        if (d.IsOffline) flags.Add(Badge("Offline", "warn"));
        if (d.IsReadOnly) flags.Add(Badge("Read-only", "muted"));
        return flags.Count == 0 ? E(null) : string.Join(" ", flags);
    }

    // ---------------------------------------------------------------- document

    private static void BeginDocument(StringBuilder sb, string title)
    {
        sb.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n")
          .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
          .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">\n")
          .Append("<meta name=\"color-scheme\" content=\"dark light\">\n")
          .Append("<meta name=\"generator\" content=\"rigvet\">\n")
          .Append("<title>Rigvet - ").Append(E(title)).Append("</title>\n<style>").Append(Css).Append("</style>\n</head>\n<body>\n<main>\n");
    }

    private static void Header(StringBuilder sb, string title, string appVersion, string machine, string os, string osVersion, DateTimeOffset capturedAt)
    {
        sb.Append("<header class=\"top\"><p class=\"brand\">Rig<span class=\"accent\">vet</span> <span class=\"muted\">vet your PC</span></p>")
          .Append("<h1>").Append(E(title)).Append("</h1><dl class=\"meta\">");
        Meta(sb, "Machine", machine);
        Meta(sb, "Operating system", string.IsNullOrWhiteSpace(osVersion) ? os : os + " " + osVersion);
        Meta(sb, "Captured", capturedAt.ToString("yyyy-MM-dd HH:mm:ss 'UTC'zzz", Inv));
        Meta(sb, "Rigvet version", appVersion);
        sb.Append("</dl></header>\n");

        static void Meta(StringBuilder sb, string label, string? value) =>
            sb.Append("<div><dt>").Append(E(label)).Append("</dt><dd>").Append(E(value)).Append("</dd></div>");
    }

    private static void EndDocument(StringBuilder sb) =>
        sb.Append("\n<footer>").Append(E(FooterText)).Append("</footer>\n</main>\n</body>\n</html>\n");

    private const string Css = """

:root{--bg:#0F0F0F;--surface:#0F0F0F;--border:#333333;--text:#FFFFFF;--muted:#A3A3A3;--accent:#E5383B;--danger:#FF5C70;--warning:#FFB020;--success:#3DDC97;color-scheme:dark}
@media (prefers-color-scheme: light){:root{--bg:#FFFFFF;--surface:#FFFFFF;--border:#D4D4D4;--text:#000000;--muted:#555555;--accent:#C8102E;--danger:#C62839;--warning:#A15C00;--success:#1C7C4F;color-scheme:light}}
@media print{:root{--bg:#FFFFFF;--surface:#FFFFFF;--border:#CCCCCC;--text:#000000;--muted:#444444;--accent:#A50D26;--danger:#A01020;--warning:#7A4500;--success:#145C3A}details{display:block}details>*{display:block}}
*{box-sizing:border-box}
html{background:var(--bg)}
body{margin:0;background:var(--bg);color:var(--text);font:14px/1.5 "Segoe UI",system-ui,-apple-system,"Helvetica Neue",Arial,sans-serif;-webkit-text-size-adjust:100%}
main{max-width:1180px;margin:0 auto;padding:24px 16px 32px}
h1{font-size:26px;margin:4px 0 16px;font-weight:600}
h2{font-size:19px;margin:0 0 12px;font-weight:600}
h3{font-size:15px;margin:16px 0 8px;font-weight:600}
.card h3{margin-top:0}
p{margin:8px 0}
a{color:var(--accent)}
code{font-family:"Cascadia Mono",Consolas,"SF Mono",Menlo,monospace;font-size:12.5px;overflow-wrap:anywhere}
.top{border-bottom:1px solid var(--border);margin-bottom:20px;padding-bottom:12px}
.brand{margin:0;font-weight:700;letter-spacing:.02em}
.brand .accent{color:var(--accent)}
.brand .muted{font-weight:400;letter-spacing:0}
.meta{display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));gap:8px 24px;margin:0}
.meta dt{color:var(--muted);font-size:12px;text-transform:uppercase;letter-spacing:.05em}
.meta dd{margin:0;overflow-wrap:anywhere}
section,nav.summary{border-top:1px solid var(--border);padding:16px 0;margin:0 0 8px}
h1::after{content:"";display:block;width:28px;height:2px;margin-top:6px;background:var(--accent)}
nav.summary ul{list-style:none;margin:0;padding:0;display:grid;grid-template-columns:repeat(auto-fill,minmax(230px,1fr));gap:6px 16px}
nav.summary a{color:var(--text);text-decoration:none}
nav.summary a:hover{text-decoration:underline}
.card{border-top:1px solid var(--border);padding:12px 0;margin:0 0 4px}
.card:last-child{margin-bottom:0}
.scroll{overflow-x:auto;margin:0 0 8px}
table{border-collapse:collapse;width:100%}
th,td{text-align:left;vertical-align:top;padding:6px 10px;border-bottom:1px solid var(--border)}
.grid thead th{color:var(--muted);font-weight:600;font-size:12px;text-transform:uppercase;letter-spacing:.04em;white-space:nowrap}
.grid tbody tr:last-child td{border-bottom:none}
.kv th{width:38%;max-width:320px;color:var(--muted);font-weight:400}
.kv tr:last-child th,.kv tr:last-child td{border-bottom:none}
.num{text-align:right;font-variant-numeric:tabular-nums}
.row-danger td{background:color-mix(in srgb,var(--danger) 10%,transparent)}
.badge{display:inline-block;padding:0 0 1px;font-size:12px;font-weight:600;border-bottom:1px solid currentColor;white-space:nowrap}
.badge.ok{color:var(--success)}
.badge.warn{color:var(--warning)}
.badge.danger{color:var(--danger)}
.badge.muted{color:var(--muted)}
.badge.accent{color:var(--accent)}
.muted{color:var(--muted)}
.note{border-top:2px solid var(--accent);padding:6px 0 0;margin:10px 0 0;max-width:60rem}
.empty{color:var(--muted);font-style:italic}
.status{display:flex;gap:10px;align-items:baseline;flex-wrap:wrap}
.status span{color:var(--muted)}
details{margin-top:10px}
summary{cursor:pointer;color:var(--accent);font-weight:600}
footer{color:var(--muted);font-size:12px;text-align:center;margin-top:24px}

""";

    // ---------------------------------------------------------------- formatting

    internal static string E(string? text) => string.IsNullOrEmpty(text) ? Dash : WebUtility.HtmlEncode(text);

    internal static string? Bytes(long? bytes)
    {
        if (bytes is not { } b)
        {
            return null;
        }

        if (b < 1024)
        {
            return b.ToString(Inv) + " B";
        }

        string[] units = ["KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];
        double value = b;
        var unit = -1;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString(value >= 100 ? "0" : "0.#", Inv) + " " + units[unit];
    }

    private static string? Num(long? value) => value?.ToString("N0", Inv);

    private static string? Num(int? value) => value?.ToString("N0", Inv);

    private static string? Pct(double? value) => value?.ToString("0.#", Inv) + (value is null ? null : " %");

    private static string? MWh(long? value) => value is null ? null : value.Value.ToString("N0", Inv) + " mWh";

    private static string? MHz(int? value) => value is null ? null : value.Value.ToString("N0", Inv) + " MHz";

    private static string? MTs(int? value) => value is null ? null : value.Value.ToString(Inv) + " MT/s";

    private static string? YesNo(bool? value) => value switch { true => "Yes", false => "No", null => null };

    private static string? JoinHubPort(string? hub, int? port) => (hub, port) switch
    {
        (null, null) => null,
        (_, null) => hub,
        (null, _) => "Port " + port.Value.ToString(Inv),
        _ => hub + ", port " + port.Value.ToString(Inv),
    };

    private static string Endpoint(string address, int? port)
    {
        var host = address.Contains(':') && !address.StartsWith('[') ? "[" + address + "]" : address;
        return port is null ? host : host + ":" + port.Value.ToString(Inv);
    }

    internal static string StatusLabel(ProbeStatus status) => status switch
    {
        ProbeStatus.Ok => "OK",
        ProbeStatus.Unavailable => "Not available",
        ProbeStatus.NeedsElevation => "Needs administrator rights",
        ProbeStatus.Unsupported => "Not supported",
        ProbeStatus.Error => "Error",
        _ => status.ToString(),
    };

    internal static string SpeedLabel(UsbSpeed speed) => speed switch
    {
        UsbSpeed.Low => "Low speed (1.5 Mb/s)",
        UsbSpeed.Full => "Full speed (12 Mb/s)",
        UsbSpeed.High => "High speed (480 Mb/s)",
        UsbSpeed.Super => "SuperSpeed (5 Gb/s)",
        UsbSpeed.SuperPlus => "SuperSpeed+ (10 Gb/s)",
        UsbSpeed.SuperPlus2x2 => "SuperSpeed+ 2x2 (20 Gb/s)",
        _ => "Unknown",
    };

    private static string BusLabel(DiskBusType bus) => bus switch
    {
        DiskBusType.Sata => "SATA",
        DiskBusType.Sas => "SAS",
        DiskBusType.Nvme => "NVMe",
        DiskBusType.Usb => "USB",
        DiskBusType.Sd => "SD",
        DiskBusType.Mmc => "MMC",
        DiskBusType.Scsi => "SCSI",
        DiskBusType.Raid => "RAID",
        DiskBusType.Virtual => "Virtual",
        DiskBusType.Other => "Other",
        _ => "Unknown",
    };

    private static string MediaLabel(DiskMediaType media) => media switch
    {
        DiskMediaType.Hdd => "HDD",
        DiskMediaType.Ssd => "SSD",
        DiskMediaType.Scm => "SCM",
        _ => "Unknown",
    };

    private static string SourceLabel(SmartSource source) => source switch
    {
        SmartSource.Smartctl => "smartctl",
        SmartSource.NativeReliabilityCounter => "Windows reliability counters",
        SmartSource.NativeNvmeLog => "NVMe health log (native)",
        _ => source.ToString(),
    };
}
