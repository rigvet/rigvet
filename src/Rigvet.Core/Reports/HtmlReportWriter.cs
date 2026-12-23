using System.Globalization;
using System.Net;
using System.Resources;
using System.Text;
using Rigvet.Core.DeviceCheck;
using Rigvet.Core.Models;

namespace Rigvet.Core.Reports;

/// <summary>
/// Builds self-contained HTML reports: inline CSS only, no scripts, no external resources, every value HTML-encoded.
/// One dedicated renderer per model type (no reflection). Theme, language and number formats come from
/// <see cref="HtmlReportOptions"/>, so an export looks and reads like the app that made it.
/// </summary>
internal sealed partial class HtmlReportWriter
{
    private const string Dash = "-";

    private static readonly ResourceManager Strings = new("Rigvet.Core.Reports.ReportStrings", typeof(HtmlReportWriter).Assembly);

    private readonly HtmlReportOptions _options;
    private readonly CultureInfo _culture;
    private readonly StringBuilder _sb;

    private HtmlReportWriter(HtmlReportOptions? options, int capacity)
    {
        _options = options ?? HtmlReportOptions.Default;
        _culture = _options.Culture;
        _sb = new StringBuilder(capacity);
    }

    // ---------------------------------------------------------------- entry points

    public static string Single<T>(ReportEnvelope<T> envelope, HtmlReportOptions? options = null) where T : class
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var w = new HtmlReportWriter(options, 16 * 1024);
        var title = w.TitleFor(envelope.Data);
        w.BeginDocument(title);
        w.Header(title, envelope.AppVersion, envelope.MachineName, envelope.Os, envelope.OsVersion, envelope.CapturedAt);
        w._sb.Append("<section>");
        w.RenderData(envelope.Data);
        w._sb.Append("</section>");
        w.EndDocument();
        return w._sb.ToString();
    }

    public static string Full(FullSystemReport report, HtmlReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        var w = new HtmlReportWriter(options, 64 * 1024);
        var title = w.T("Doc_SystemReport");
        w.BeginDocument(title);
        w.Header(title, report.AppVersion, report.MachineName, report.Os, report.OsVersion, report.CapturedAt);

        w.Contents(report);
        w.Section("battery", "Section_Battery", report.Battery, w.Battery);
        w.Section("cpu", "Section_Cpu", report.Cpu, w.Cpu);
        w.Section("gpu", "Section_Gpu", report.Gpu, w.Gpu);
        w.Section("memory", "Section_Memory", report.Memory, w.Memory);
        w.Section("disks", "Section_Disks", report.Disks, w.Disks);
        w.Section("smart", "Section_Smart", report.Smart, w.Smart);
        w.Section("usb", "Section_Usb", report.Usb, w.Usb);
        w.Section("net", "Section_Net", report.NetPorts, w.NetPorts);

        w.EndDocument();
        return w._sb.ToString();
    }

    /// <summary>The localized report string for <paramref name="key"/> in <paramref name="culture"/> (English fallback).</summary>
    internal static string Text(string key, CultureInfo culture) => Strings.GetString(key, culture) ?? key;

    private string T(string key) => Text(key, _culture);

    private string F(string key, params object?[] args) => string.Format(_culture, T(key), args);

    private void Contents(FullSystemReport r)
    {
        _sb.Append("<nav class=\"summary\"><h2>").Append(E(T("Doc_Summary"))).Append("</h2><ul>");
        Item("battery", "Section_Battery", r.Battery.Status);
        Item("cpu", "Section_Cpu", r.Cpu.Status);
        Item("gpu", "Section_Gpu", r.Gpu.Status);
        Item("memory", "Section_Memory", r.Memory.Status);
        Item("disks", "Section_Disks", r.Disks.Status);
        Item("smart", "Section_Smart", r.Smart.Status);
        Item("usb", "Section_Usb", r.Usb.Status);
        Item("net", "Section_Net", r.NetPorts.Status);
        _sb.Append("</ul></nav>");

        void Item(string id, string titleKey, ProbeStatus status)
        {
            _sb.Append("<li><a href=\"#").Append(id).Append("\">").Append(E(T(titleKey))).Append("</a> ")
               .Append(Badge(StatusLabel(status), status == ProbeStatus.Ok ? "ok" : status == ProbeStatus.Error ? "danger" : "muted"))
               .Append("</li>");
        }
    }

    private void Section<TData>(string id, string titleKey, ProbeResult<TData> result, Action<TData> render) where TData : class
    {
        _sb.Append("<section id=\"").Append(id).Append("\"><h2>").Append(E(T(titleKey))).Append("</h2>");
        if (result.Status == ProbeStatus.Ok && result.Data is { } data)
        {
            render(data);
            if (!string.IsNullOrWhiteSpace(result.Message))
            {
                _sb.Append("<p class=\"note\">").Append(E(result.Message)).Append("</p>");
            }
        }
        else
        {
            var kind = result.Status == ProbeStatus.Error ? "danger" : result.Status == ProbeStatus.Ok ? "warn" : "muted";
            _sb.Append("<div class=\"status status-").Append(kind).Append("\">")
               .Append(Badge(result.Status == ProbeStatus.Ok ? T("Status_NoData") : StatusLabel(result.Status), kind));
            if (!string.IsNullOrWhiteSpace(result.Message))
            {
                _sb.Append(" <span>").Append(E(result.Message)).Append("</span>");
            }

            _sb.Append("</div>");
        }

        _sb.Append("</section>");
    }

    private string TitleFor(object data) => T(data switch
    {
        BatteryReport => "Title_Battery",
        CpuReport => "Title_Cpu",
        GpuReport => "Title_Gpu",
        MemoryReport => "Title_Memory",
        DiskReport => "Title_Disks",
        SmartReport => "Title_Smart",
        UsbReport => "Title_Usb",
        NetPortReport => "Title_Net",
        BenchmarkReport => "Title_Benchmark",
        DeviceCheckReport => "Title_DeviceCheck",
        OsInfoReport => "Title_OsInfo",
        UpdateReport => "Title_Updates",
        DevToolsReport => "Title_DevTools",
        _ => throw new NotSupportedException($"No HTML renderer for {data.GetType().Name}."),
    });

    private void RenderData(object data)
    {
        switch (data)
        {
            case BatteryReport b: Battery(b); break;
            case CpuReport c: Cpu(c); break;
            case GpuReport g: Gpu(g); break;
            case MemoryReport m: Memory(m); break;
            case DiskReport d: Disks(d); break;
            case SmartReport s: Smart(s); break;
            case UsbReport u: Usb(u); break;
            case NetPortReport n: NetPorts(n); break;
            case BenchmarkReport b: Benchmark(b); break;
            case DeviceCheckReport c: DeviceCheck(c); break;
            case OsInfoReport o: OsInfo(o); break;
            case UpdateReport u: Updates(u); break;
            case DevToolsReport d: DevTools(d); break;
            default: throw new NotSupportedException($"No HTML renderer for {data.GetType().Name}.");
        }
    }

    // ---------------------------------------------------------------- renderers

    private void Battery(BatteryReport report)
    {
        if (report.Batteries.Count == 0)
        {
            Empty("Battery_None");
            return;
        }

        foreach (var b in report.Batteries)
        {
            var health = b.HealthPercent;
            var healthHtml = health is null ? E(null)
                : Badge(Pct(health)!, health < 50 ? "danger" : health < 80 ? "warn" : "ok");
            Card(b.Name, null,
            [
                (T("Common_Manufacturer"), E(b.Manufacturer)),
                (T("Common_SerialNumber"), E(b.SerialNumber)),
                (T("Battery_Chemistry"), E(b.Chemistry)),
                (T("Battery_DesignCapacity"), E(MWh(b.DesignCapacityMWh))),
                (T("Battery_FullChargeCapacity"), E(MWh(b.FullChargeCapacityMWh))),
                (T("Battery_Health"), healthHtml),
                (T("Battery_CycleCount"), E(Num(b.CycleCount))),
                (T("Battery_Charge"), E(b.ChargePercent is { } c ? Pct(c) : null)),
                (T("Battery_Charging"), E(YesNo(b.IsCharging))),
                (T("Battery_OnAc"), E(YesNo(b.IsOnAcPower))),
            ]);
        }
    }

    private void Cpu(CpuReport report)
    {
        if (report.Processors.Count == 0)
        {
            Empty("Cpu_None");
            return;
        }

        foreach (var c in report.Processors)
        {
            Card(c.Name, null,
            [
                (T("Common_Manufacturer"), E(c.Manufacturer)),
                (T("Cpu_Architecture"), E(c.Architecture)),
                (T("Cpu_PhysicalCores"), E(Num(c.PhysicalCores))),
                (T("Cpu_LogicalProcessors"), E(Num(c.LogicalProcessors))),
                (T("Cpu_BaseClock"), E(MHz(c.BaseClockMHz))),
                (T("Cpu_CurrentClock"), E(MHz(c.CurrentClockMHz))),
                (T("Cpu_L2Cache"), E(Bytes(c.L2CacheBytes))),
                (T("Cpu_L3Cache"), E(Bytes(c.L3CacheBytes))),
                (T("Cpu_Socket"), E(c.Socket)),
                (T("Cpu_Virtualization"), E(YesNo(c.VirtualizationEnabled))),
                (T("Cpu_Load"), E(Pct(c.LoadPercent))),
                (T("Cpu_Performance"), E(Pct(c.PerformancePercent))),
            ]);
        }
    }

    private void Gpu(GpuReport report)
    {
        if (report.Adapters.Count == 0)
        {
            Empty("Gpu_None");
            return;
        }

        foreach (var g in report.Adapters)
        {
            string? resolution = g.HorizontalResolution is { } w && g.VerticalResolution is { } h
                ? w.ToString(_culture) + " × " + h.ToString(_culture) + (g.RefreshRateHz is { } hz ? " @ " + F("Unit_Hz", hz.ToString(_culture)) : "")
                : null;
            var resets = g.DriverResetsLast30Days is { } r
                ? Badge(r.ToString(_culture), r > 0 ? "warn" : "ok")
                : E(null);
            Card(g.Name, null,
            [
                (T("Gpu_Vendor"), E(g.Vendor)),
                (T("Gpu_DriverVersion"), E(g.DriverVersion)),
                (T("Gpu_DriverDate"), E(g.DriverDate?.ToString("d", _culture))),
                (T("Gpu_Vram"), E(Bytes(g.VramBytes))),
                (T("Gpu_Mode"), E(resolution)),
                (T("Gpu_Load"), E(Pct(g.LoadPercent))),
                (T("Gpu_DriverResets"), resets),
                (T("Common_Status"), E(g.Status)),
            ]);
        }
    }

    private void Memory(MemoryReport m)
    {
        string? used = m.AvailableBytes is { } avail && m.TotalBytes > 0
            ? Pct(Math.Round((m.TotalBytes - avail) * 100.0 / m.TotalBytes, 1))
            : null;
        KeyValues(
        [
            (T("Memory_Installed"), E(Bytes(m.TotalBytes))),
            (T("Memory_Available"), E(Bytes(m.AvailableBytes))),
            (T("Memory_InUse"), E(used)),
            (T("Memory_Slots"), E(m.SlotsTotal is { } slots ? F("Memory_SlotsUsed", m.Modules.Count.ToString(_culture), slots.ToString(_culture)) : null)),
        ]);

        _sb.Append("<h3>").Append(E(T("Memory_Modules"))).Append("</h3>");
        if (m.Modules.Count == 0)
        {
            Empty("Memory_NoModules");
            return;
        }

        Table(
            [T("Memory_Slot"), T("Memory_Bank"), T("Memory_Capacity"), T("Common_Type"), T("Memory_FormFactor"), T("Memory_RatedSpeed"),
             T("Memory_RunningAt"), T("Common_Manufacturer"), T("Memory_PartNumber"), T("Common_Serial")],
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

    private void Disks(DiskReport report)
    {
        if (report.Disks.Count == 0)
        {
            Empty("Disks_None");
            return;
        }

        Table(
            ["#", T("Common_Model"), T("Common_Serial"), T("Common_Firmware"), T("Common_Size"), T("Common_Bus"), T("Disks_Media"),
             T("Disks_PartitionStyle"), T("Disks_Flags"), T("Disks_OsHealth")],
            report.Disks.Select(d => new[]
            {
                E(d.Number.ToString(_culture)), E(d.Model), E(d.SerialNumber), E(d.FirmwareVersion), E(Bytes(d.SizeBytes)),
                E(BusLabel(d.BusType)), E(MediaLabel(d.MediaType)), E(d.PartitionStyle), DiskFlags(d), HealthText(d.HealthStatus),
            }), numericColumns: [0, 4]);

        var volumes = report.Disks.SelectMany(d => d.Volumes.Select(v => (Disk: d.Number, Volume: v))).ToList();
        _sb.Append("<h3>").Append(E(T("Disks_Volumes"))).Append("</h3>");
        if (volumes.Count == 0)
        {
            Empty("Disks_NoVolumes");
            return;
        }

        Table(
            [T("Common_Disk"), T("Disks_Drive"), T("Common_Label"), T("Common_FileSystem"), T("Common_Size"), T("Disks_Free"),
             T("Disks_Used"), T("Disks_OsHealth")],
            volumes.Select(x =>
            {
                var v = x.Volume;
                string? usedPct = v.SizeBytes is > 0 && v.FreeBytes is { } free
                    ? Pct(Math.Round((v.SizeBytes.Value - free) * 100.0 / v.SizeBytes.Value, 1))
                    : null;
                return new[]
                {
                    E(x.Disk.ToString(_culture)), E(v.DriveLetter), E(v.Label), E(v.FileSystem), E(Bytes(v.SizeBytes)),
                    E(Bytes(v.FreeBytes)), E(usedPct), HealthText(v.HealthStatus),
                };
            }), numericColumns: [0, 4, 5, 6]);
    }

    private void Smart(SmartReport report)
    {
        if (report.Disks.Count == 0)
        {
            Empty("Smart_None");
            return;
        }

        foreach (var d in report.Disks)
        {
            var title = d.DiskNumber is { } n ? F("Smart_DiskTitle", n.ToString(_culture), d.Model) : d.Model;
            (string Label, string ValueHtml)[] rows =
            [
                (T("Common_SerialNumber"), E(d.SerialNumber)),
                (T("Smart_Temperature"), E(d.TemperatureCelsius is { } t ? t.ToString(_culture) + " °C" : null)),
                (T("Smart_PowerOnHours"), E(Num(d.PowerOnHours))),
                (T("Smart_PowerCycles"), E(Num(d.PowerCycles))),
                (T("Smart_Wear"), d.PercentageUsed is { } pu
                    ? Badge(Pct(pu)!, pu >= 90 ? "warn" : "ok")
                    : E(null)),
                (T("Smart_MediaErrors"), CountBadge(d.MediaErrors)),
                (T("Smart_Reallocated"), CountBadge(d.ReallocatedSectors)),
                (T("Smart_Pending"), CountBadge(d.PendingSectors)),
                (T("Smart_ReadErrors"), CountBadge(d.ReadErrorsTotal)),
                (T("Smart_WriteErrors"), CountBadge(d.WriteErrorsTotal)),
                (T("Smart_Source"), E(SourceLabel(d.Source))),
            ];

            // Drives without SMART data (e.g. behind a USB bridge) would otherwise show a long list of dashes.
            // The first row (serial number) always stays so the drive can be identified.
            Card(title, VerdictBadge(d.Verdict), rows.Where((r, i) => i == 0 || r.ValueHtml != Dash).ToArray(),
            note: d.Note,
            after: d.Attributes.Count == 0 ? null : () =>
            {
                _sb.Append("<details><summary>").Append(E(F("Smart_Attributes", d.Attributes.Count.ToString(_culture)))).Append("</summary>");
                Table(
                    [T("Smart_ColId"), T("Smart_ColAttribute"), T("Common_Value"), T("Smart_ColWorst"), T("Smart_ColThreshold"),
                     T("Smart_ColRaw"), T("Common_Status")],
                    d.Attributes.Select(a => new[]
                    {
                        E(a.Id.ToString(_culture)), E(a.Name.Replace('_', ' ')), E(Num(a.Value)), E(Num(a.Worst)), E(Num(a.Threshold)),
                        E(a.Raw), a.FailingNow ? Badge(T("Smart_FailingNow"), "danger") : Badge(T("Status_Ok"), "ok"),
                    }), numericColumns: [0, 2, 3, 4],
                    rowClass: i => d.Attributes[i].FailingNow ? "row-danger" : null);
                _sb.Append("</details>");
            });
        }
    }

    private void Usb(UsbReport report)
    {
        _sb.Append("<h3>").Append(E(T("Usb_Controllers"))).Append("</h3>");
        if (report.Controllers.Count == 0)
        {
            Empty("Usb_NoControllers");
        }
        else
        {
            Table([T("Common_Name"), T("Common_Manufacturer"), T("Usb_DeviceId")],
                report.Controllers.Select(c => new[] { E(c.Name), E(c.Manufacturer), Mono(c.DeviceId) }));
        }

        _sb.Append("<h3>").Append(E(T("Usb_Devices"))).Append("</h3>");
        if (report.Devices.Count == 0)
        {
            Empty("Usb_NoDevices");
            return;
        }

        _sb.Append("<p class=\"muted\">").Append(E(T("Usb_LinkNote"))).Append("</p>");
        Table(
            [T("Common_Name"), T("Common_Manufacturer"), T("Usb_VidPid"), T("Usb_Class"), T("Usb_HubPort"), T("Usb_LinkSpeed"),
             T("Usb_DeviceSupports"), T("Common_Status")],
            report.Devices.Select(d => new[]
            {
                E(d.Name), E(d.Manufacturer), Mono(d.VendorProductId), E(d.DeviceClass),
                E(JoinHubPort(d.HubName, d.PortNumber)),
                d.IsLinkSlowerThanDevice
                    ? Badge(SpeedLabel(d.LinkSpeed), "warn") + " <span class=\"muted\">" + E(T("Usb_SlowerThanDevice")) + "</span>"
                    : E(SpeedLabel(d.LinkSpeed)),
                E(d.MaxSupportedSpeed is { } max ? SpeedLabel(max) : null),
                E(d.Status),
            }));
    }

    private void NetPorts(NetPortReport report)
    {
        if (!report.IncludesAllUsersProcesses)
        {
            _sb.Append("<p class=\"muted\">").Append(E(T("Net_AllUsersNote"))).Append("</p>");
        }

        if (report.Endpoints.Count == 0)
        {
            Empty("Net_None");
            return;
        }

        var listening = report.Endpoints.Count(e => e.Protocol == NetProtocol.Udp || string.Equals(e.State, "Listen", StringComparison.OrdinalIgnoreCase));
        _sb.Append("<p class=\"muted\">")
           .Append(E(F("Net_Counts", report.Endpoints.Count.ToString("N0", _culture), listening.ToString("N0", _culture))))
           .Append("</p>");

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
                E(e.ProcessId?.ToString(CultureInfo.InvariantCulture)),
                E(e.ProcessName),
            });
        Table([T("Net_Protocol"), T("Net_Local"), T("Net_Remote"), T("Net_State"), T("Net_Pid"), T("Net_Process")], rows, numericColumns: [4]);
    }

    // ---------------------------------------------------------------- device check

    private void DeviceCheck(DeviceCheckReport report)
    {
        var s = report.Summary;
        var localized = _options.CheckItemName is not null || _options.CheckItemExplanation is not null;
        IReadOnlyList<string> topIssues = localized
            ? [.. DeviceCheckReport.TopIssues(report.Items).Select(i => ItemName(i) + ": " + Explanation(i))]
            : s.TopIssues;

        Card(T("Doc_Summary"), null,
        [
            (T("Check_Good"), Badge(s.Good.ToString(_culture), "ok")),
            (T("Check_Attention"), Badge(s.Attention.ToString(_culture), s.Attention > 0 ? "warn" : "muted")),
            (T("Check_Problem"), Badge(s.Problem.ToString(_culture), s.Problem > 0 ? "danger" : "muted")),
            (T("Check_NotAvailable"), E(s.NotAvailable.ToString(_culture))),
            (T("Check_NeedsElevation"), E(s.NeedsElevation.ToString(_culture))),
            (T("Check_Started"), E(report.StartedAt.ToString("g", _culture))),
            (T("Check_Duration"), E(F("Unit_Seconds", report.DurationSeconds.ToString("0", _culture)))),
        ], note: report.SerialNumbersHidden ? T("Check_SerialsHidden") : null, after: () =>
        {
            if (topIssues.Count > 0)
            {
                _sb.Append("<h3>").Append(E(T("Check_TopIssues"))).Append("</h3><ul>");
                foreach (var issue in topIssues)
                {
                    _sb.Append("<li>").Append(E(issue)).Append("</li>");
                }

                _sb.Append("</ul>");
            }
        });

        foreach (var group in report.Items.GroupBy(i => i.Category))
        {
            _sb.Append("<h3>").Append(E(T("Check_Cat_" + group.Key))).Append("</h3>");
            Table([T("Check_ColCheck"), T("Common_Value"), T("Check_ColResult"), T("Check_ColWhy")],
                group.Select(i => new[] { E(ItemName(i)), E(i.Value), CheckBadge(i.Verdict), E(Explanation(i)) }));
        }

        if (report.CpuLoad is { Samples.Count: > 0 } load)
        {
            _sb.Append("<h3>").Append(E(T("Check_LoadSamples"))).Append("</h3>");
            Table([T("Check_ColSeconds"), T("Check_ColLoad"), T("Check_ColClock"), T("Check_ColTemperature")],
                load.Samples.Select(x => new[]
                {
                    E(x.Seconds.ToString("0.#", _culture)), E(x.LoadPercent?.ToString("0", _culture)), E(x.PerformancePercent?.ToString("0", _culture)),
                    E(x.TemperatureCelsius?.ToString("0.#", _culture)),
                }), numericColumns: [0, 1, 2, 3]);
        }

        string ItemName(DeviceCheckItem i) =>
            _options.CheckItemName?.Invoke(i) ?? (i.Subject is null ? i.Name : i.Name + " - " + i.Subject);

        string Explanation(DeviceCheckItem i) => _options.CheckItemExplanation?.Invoke(i) ?? i.Explanation;

        string CheckBadge(CheckVerdict v) => v switch
        {
            CheckVerdict.Good => Badge(T("Check_Good"), "ok"),
            CheckVerdict.Attention => Badge(T("Check_Attention"), "warn"),
            CheckVerdict.Problem => Badge(T("Check_Problem"), "danger"),
            CheckVerdict.Info => Badge(T("Check_Info"), "accent"),
            CheckVerdict.NeedsElevation => Badge(T("Check_NeedsElevation"), "muted"),
            _ => Badge(T("Check_NotAvailable"), "muted"),
        };
    }

    // ---------------------------------------------------------------- benchmark

    private void Benchmark(BenchmarkReport report)
    {
        var v = report.Volume;
        var o = report.Options;
        Card(F("Bench_Volume", v.DriveLetter), null,
        [
            (T("Common_Label"), E(v.Label)),
            (T("Common_FileSystem"), E(v.FileSystem)),
            (T("Common_Size"), E(Bytes(v.SizeBytes))),
            (T("Common_Disk"), E(v.DiskNumber?.ToString(_culture))),
            (T("Bench_DiskModel"), E(v.DiskModel)),
            (T("Common_Bus"), E(v.DiskBusType is { } bus ? BusLabel(bus) : null)),
            (T("Bench_TestFileSize"), E(Bytes(o.TestSizeBytes))),
            (T("Bench_Passes"), E(o.Passes.ToString(_culture))),
            (T("Bench_PassDuration"), E(F("Unit_Seconds", o.PassDurationSeconds.ToString("0.###", _culture)))),
            (T("Bench_Score"), E(T(o.Score == Rigvet.Core.Benchmark.BenchmarkScore.Best ? "Bench_BestPass" : "Bench_MedianPass"))),
        ], note: T("Bench_Note"));

        if (report.Tests.Count == 0)
        {
            Empty("Bench_NoResults");
            return;
        }

        Table(
            [T("Bench_ColTest"), T("Bench_ColReadMBps"), T("Bench_ColWriteMBps"), T("Bench_ColReadIops"), T("Bench_ColWriteIops")],
            report.Tests.Select(t => new[]
            {
                Mono(t.Name), E(Rate(t.ReadMBps, "N2")), E(Rate(t.WriteMBps, "N2")), E(Rate(t.ReadIops, "N0")), E(Rate(t.WriteIops, "N0")),
            }), numericColumns: [1, 2, 3, 4]);

        string? Rate(double? value, string format) => value?.ToString(format, _culture);
    }

    // ---------------------------------------------------------------- building blocks

    private void Card(string title, string? titleBadgeHtml, (string Label, string ValueHtml)[] rows,
        string? note = null, Action? after = null)
    {
        _sb.Append("<div class=\"card\"><h3>").Append(E(title));
        if (titleBadgeHtml is not null)
        {
            _sb.Append(' ').Append(titleBadgeHtml);
        }

        _sb.Append("</h3>");
        KeyValues(rows);
        if (!string.IsNullOrWhiteSpace(note))
        {
            _sb.Append("<p class=\"note\">").Append(E(note)).Append("</p>");
        }

        after?.Invoke();
        _sb.Append("</div>");
    }

    private void KeyValues((string Label, string ValueHtml)[] rows)
    {
        _sb.Append("<table class=\"kv\"><tbody>");
        foreach (var (label, value) in rows)
        {
            _sb.Append("<tr><th scope=\"row\">").Append(E(label)).Append("</th><td>").Append(value).Append("</td></tr>");
        }

        _sb.Append("</tbody></table>");
    }

    private void Table(string[] headers, IEnumerable<string[]> rows, int[]? numericColumns = null, Func<int, string?>? rowClass = null)
    {
        numericColumns ??= [];
        _sb.Append("<div class=\"scroll\"><table class=\"grid\"><thead><tr>");
        for (var i = 0; i < headers.Length; i++)
        {
            _sb.Append(numericColumns.Contains(i) ? "<th scope=\"col\" class=\"num\">" : "<th scope=\"col\">").Append(E(headers[i])).Append("</th>");
        }

        _sb.Append("</tr></thead><tbody>");
        var index = 0;
        foreach (var row in rows)
        {
            var cls = rowClass?.Invoke(index);
            _sb.Append(cls is null ? "<tr>" : "<tr class=\"" + cls + "\">");
            for (var i = 0; i < row.Length; i++)
            {
                _sb.Append(numericColumns.Contains(i) ? "<td class=\"num\">" : "<td>").Append(row[i]).Append("</td>");
            }

            _sb.Append("</tr>");
            index++;
        }

        _sb.Append("</tbody></table></div>");
    }

    private void Empty(string key) => _sb.Append("<p class=\"empty\">").Append(E(T(key))).Append("</p>");

    private static string Badge(string text, string kind) => "<span class=\"badge " + kind + "\">" + E(text) + "</span>";

    private static string Mono(string? text) => text is null ? E(null) : "<code>" + E(text) + "</code>";

    private string CountBadge(long? count) => count switch
    {
        null => E(null),
        > 0 => Badge(Num(count)!, "warn"),
        _ => E(Num(count)),
    };

    private string VerdictBadge(HealthVerdict v) => v switch
    {
        HealthVerdict.Healthy => Badge(T("Smart_Healthy"), "ok"),
        HealthVerdict.Warning => Badge(T("Smart_Warning"), "warn"),
        HealthVerdict.Failing => Badge(T("Smart_Failing"), "danger"),
        HealthVerdict.NotAvailableThroughAdapter => Badge(T("Smart_NotThroughAdapter"), "muted"),
        _ => Badge(T("Common_Unknown"), "muted"),
    };

    /// <summary>Health as Windows reports it; the known words are translated, anything else is shown as is.</summary>
    private string HealthText(string? health) => health switch
    {
        null => E(null),
        _ when health.Equals("Healthy", StringComparison.OrdinalIgnoreCase) || health.Equals("OK", StringComparison.OrdinalIgnoreCase)
            => Badge(health.Equals("OK", StringComparison.OrdinalIgnoreCase) ? T("Status_Ok") : T("Health_Healthy"), "ok"),
        _ when health.Equals("Unhealthy", StringComparison.OrdinalIgnoreCase)
            => Badge(T("Health_Unhealthy"), "danger"),
        _ when health.Contains("fail", StringComparison.OrdinalIgnoreCase)
            => Badge(health, "danger"),
        _ when health.Equals("Warning", StringComparison.OrdinalIgnoreCase) => Badge(T("Health_Warning"), "warn"),
        _ => E(health),
    };

    private string DiskFlags(DiskInfo d)
    {
        var flags = new List<string>();
        if (d.IsSystem) flags.Add(Badge(T("Disks_FlagSystem"), "accent"));
        if (d.IsBoot) flags.Add(Badge(T("Disks_FlagBoot"), "accent"));
        if (d.IsRemovable) flags.Add(Badge(T("Disks_FlagRemovable"), "muted"));
        if (d.IsOffline) flags.Add(Badge(T("Disks_FlagOffline"), "warn"));
        if (d.IsReadOnly) flags.Add(Badge(T("Disks_FlagReadOnly"), "muted"));
        return flags.Count == 0 ? E(null) : string.Join(" ", flags);
    }

    // ---------------------------------------------------------------- document

    private void BeginDocument(string title)
    {
        var lang = _culture.Equals(CultureInfo.InvariantCulture) ? "en" : _culture.TwoLetterISOLanguageName;
        var scheme = _options.Theme switch
        {
            ReportTheme.Dark => "dark",
            ReportTheme.Light => "light",
            _ => "dark light",
        };
        _sb.Append("<!DOCTYPE html>\n<html lang=\"").Append(E(lang)).Append("\">\n<head>\n<meta charset=\"utf-8\">\n")
           .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
           .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">\n")
           .Append("<meta name=\"color-scheme\" content=\"").Append(scheme).Append("\">\n")
           .Append("<meta name=\"generator\" content=\"rigvet\">\n")
           .Append("<title>Rigvet - ").Append(E(title)).Append("</title>\n<style>")
           .Append(ThemeCss(_options.Theme)).Append(Css).Append("</style>\n</head>\n<body>\n<main>\n");
    }

    private void Header(string title, string appVersion, string machine, string os, string osVersion, DateTimeOffset capturedAt)
    {
        _sb.Append("<header class=\"top\"><p class=\"brand\">Rig<span class=\"accent\">vet</span> <span class=\"muted\">")
           .Append(E(T("Doc_Tagline"))).Append("</span></p>")
           .Append("<h1>").Append(E(title)).Append("</h1><dl class=\"meta\">");
        Meta(T("Meta_Machine"), machine);
        Meta(T("Meta_Os"), string.IsNullOrWhiteSpace(osVersion) ? os : os + " " + osVersion);
        Meta(T("Meta_Captured"), capturedAt.ToString("G", _culture) + capturedAt.ToString(" 'UTC'zzz", CultureInfo.InvariantCulture));
        Meta(T("Meta_Version"), appVersion);
        _sb.Append("</dl></header>\n");

        void Meta(string label, string? value) =>
            _sb.Append("<div><dt>").Append(E(label)).Append("</dt><dd>").Append(E(value)).Append("</dd></div>");
    }

    private void EndDocument() =>
        _sb.Append("\n<footer>").Append(E(T("Doc_Footer"))).Append("</footer>\n</main>\n</body>\n</html>\n");

    // Same values as Themes/Tokens.Dark.axaml and Tokens.Light.axaml in the app.
    private const string DarkVars = "--bg:#0F0F0F;--border:#333333;--text:#FFFFFF;--muted:#A3A3A3;--accent:#E5383B;--danger:#FF5C70;--warning:#FFB020;--success:#3DDC97;color-scheme:dark";
    private const string LightVars = "--bg:#FFFFFF;--border:#D4D4D4;--text:#000000;--muted:#555555;--accent:#C8102E;--danger:#C62839;--warning:#A15C00;--success:#1C7C4F;color-scheme:light";

    private static string ThemeCss(ReportTheme theme) => theme switch
    {
        ReportTheme.Dark => "\n:root{" + DarkVars + "}",
        ReportTheme.Light => "\n:root{" + LightVars + "}",
        _ => "\n:root{" + DarkVars + "}\n@media (prefers-color-scheme: light){:root{" + LightVars + "}}",
    };

    private const string Css = """

@media print{:root{--bg:#FFFFFF;--border:#CCCCCC;--text:#000000;--muted:#444444;--accent:#A50D26;--danger:#A01020;--warning:#7A4500;--success:#145C3A;color-scheme:light}details{display:block}details>*{display:block}}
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
nav.summary ul{list-style:none;margin:0;padding:0;display:grid;grid-template-columns:repeat(auto-fill,minmax(260px,1fr));gap:6px 16px}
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

    /// <summary>
    /// Escapes the five markup characters only. <see cref="WebUtility.HtmlEncode"/> also turns letters such as "ü" into
    /// numeric entities, which is valid but makes German text unreadable in the source; the file is UTF-8 anyway.
    /// </summary>
    internal static string E(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Dash;
        }

        if (text.AsSpan().IndexOfAny("&<>\"'") < 0)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length + 16);
        foreach (var c in text)
        {
            _ = c switch
            {
                '&' => sb.Append("&amp;"),
                '<' => sb.Append("&lt;"),
                '>' => sb.Append("&gt;"),
                '"' => sb.Append("&quot;"),
                '\'' => sb.Append("&#39;"),
                _ => sb.Append(c),
            };
        }

        return sb.ToString();
    }

    /// <summary>Binary size with the app's units (1 KB = 1024 B): "932 GB", "1,8 TB", "1,5 КБ".</summary>
    internal static string? Bytes(long? bytes, CultureInfo culture)
    {
        if (bytes is not { } b)
        {
            return null;
        }

        string[] units = ["Unit_B", "Unit_KB", "Unit_MB", "Unit_GB", "Unit_TB", "Unit_PB"];
        double value = Math.Abs(b);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var sign = b < 0 ? "-" : string.Empty;
        var number = unit == 0 ? value.ToString("0", culture) : value.ToString(value < 10 ? "0.#" : "0", culture);
        return sign + number + " " + Text(units[unit], culture);
    }

    private string? Bytes(long? bytes) => Bytes(bytes, _culture);

    private string? Num(long? value) => value?.ToString("N0", _culture);

    private string? Num(int? value) => value?.ToString("N0", _culture);

    private string? Pct(double? value) => value is { } v ? v.ToString("0.#", _culture) + " %" : null;

    private string? MWh(long? value) => value is { } v ? F("Unit_MWh", v.ToString("N0", _culture)) : null;

    private string? MHz(int? value) => value is { } v ? F("Unit_MHz", v.ToString("N0", _culture)) : null;

    private string? MTs(int? value) => value is { } v ? F("Unit_MTs", v.ToString("N0", _culture)) : null;

    private string? YesNo(bool? value) => value switch { true => T("Common_Yes"), false => T("Common_No"), null => null };

    private string? JoinHubPort(string? hub, int? port) => (hub, port) switch
    {
        (null, null) => null,
        (_, null) => hub,
        (null, _) => F("Usb_Port", port.Value.ToString(_culture)),
        _ => F("Usb_HubAndPort", hub, port.Value.ToString(_culture)),
    };

    private static string Endpoint(string address, int? port)
    {
        var host = address.Contains(':') && !address.StartsWith('[') ? "[" + address + "]" : address;
        return port is null ? host : host + ":" + port.Value.ToString(CultureInfo.InvariantCulture);
    }

    private string StatusLabel(ProbeStatus status) => status switch
    {
        ProbeStatus.Ok => T("Status_Ok"),
        ProbeStatus.Unavailable => T("Status_Unavailable"),
        ProbeStatus.NeedsElevation => T("Status_NeedsElevation"),
        ProbeStatus.Unsupported => T("Status_Unsupported"),
        ProbeStatus.Error => T("Status_Error"),
        _ => status.ToString(),
    };

    private string SpeedLabel(UsbSpeed speed) => speed switch
    {
        UsbSpeed.Low => T("Usb_SpeedLow"),
        UsbSpeed.Full => T("Usb_SpeedFull"),
        UsbSpeed.High => T("Usb_SpeedHigh"),
        UsbSpeed.Super => T("Usb_SpeedSuper"),
        UsbSpeed.SuperPlus => T("Usb_SpeedSuperPlus"),
        UsbSpeed.SuperPlus2x2 => T("Usb_SpeedSuperPlus2x2"),
        _ => T("Common_Unknown"),
    };

    private string BusLabel(DiskBusType bus) => bus switch
    {
        DiskBusType.Sata => "SATA",
        DiskBusType.Sas => "SAS",
        DiskBusType.Nvme => "NVMe",
        DiskBusType.Usb => "USB",
        DiskBusType.Sd => "SD",
        DiskBusType.Mmc => "MMC",
        DiskBusType.Scsi => "SCSI",
        DiskBusType.Raid => "RAID",
        DiskBusType.Virtual => T("Common_Virtual"),
        DiskBusType.Other => T("Common_Other"),
        _ => T("Common_Unknown"),
    };

    private string MediaLabel(DiskMediaType media) => media switch
    {
        DiskMediaType.Hdd => "HDD",
        DiskMediaType.Ssd => "SSD",
        DiskMediaType.Scm => "SCM",
        _ => T("Common_Unknown"),
    };

    private string SourceLabel(SmartSource source) => source switch
    {
        SmartSource.Smartctl => "smartctl",
        SmartSource.NativeReliabilityCounter => T("Smart_SourceReliability"),
        SmartSource.NativeNvmeLog => T("Smart_SourceNvme"),
        _ => source.ToString(),
    };
}
