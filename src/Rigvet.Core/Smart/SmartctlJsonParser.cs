using System.Globalization;
using System.Text.Json;
using Rigvet.Core.Models;

namespace Rigvet.Core.Smart;

/// <summary>A device line from <c>smartctl --scan-open --json</c>.</summary>
public sealed record SmartctlDevice(string Name, string Type, string? InfoName, string? Protocol);

/// <summary>Parses smartctl JSON output (smartmontools 7.x, <c>--json</c>). Pure, OS-independent, unit tested with fixtures.</summary>
/// <remarks>
/// Lenient by design: missing or oddly typed fields become null; only input that is not JSON at all throws
/// <see cref="FormatException"/>. Uses <see cref="JsonDocument"/> only (no reflection), so it is trim/AOT safe.
/// </remarks>
public static class SmartctlJsonParser
{
    /// <summary>smartctl exit status bit 1: device open failed / no IDENTIFY data / low-power mode.</summary>
    internal const int ExitDeviceOpenFailed = 1 << 1;

    /// <summary>ATA attribute id for Reallocated_Sector_Ct.</summary>
    internal const int AttrReallocated = 5;

    /// <summary>ATA attribute id for Current_Pending_Sector.</summary>
    internal const int AttrPending = 197;

    /// <summary>NVMe "percentage used" at or above this value is a warning.</summary>
    internal const int WornPercentageThreshold = 90;

    internal const string AdapterNote =
        "SMART health is not available through this USB adapter/bridge. Connect the drive directly (SATA/NVMe) to read its health.";

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>Parses the output of <c>smartctl --json -a &lt;device&gt;</c>.</summary>
    public static SmartDiskHealth Parse(string json, int? diskNumber = null)
    {
        using var doc = ParseDocument(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return new SmartDiskHealth(diskNumber, "Unknown disk", null, SmartSource.Smartctl, HealthVerdict.Unknown,
                null, null, null, null, null, null, null, null, null, [], "smartctl returned no device data.");
        }

        var device = Prop(root, "device");
        var deviceName = Str(device, "name");
        var deviceType = Str(device, "type");
        var infoName = Str(device, "info_name");
        var protocol = Str(device, "protocol");

        var model = Str(root, "model_name")
                    ?? JoinNonEmpty(Str(root, "scsi_vendor"), Str(root, "scsi_product") ?? Str(root, "scsi_model_name"))
                    ?? deviceName
                    ?? "Unknown disk";
        var serial = Str(root, "serial_number");

        var nvmeLog = Prop(root, "nvme_smart_health_information_log");
        var attributes = ParseAttributes(Prop(Prop(root, "ata_smart_attributes"), "table"));

        var temperature = ToInt(Long(Prop(root, "temperature"), "current")) ?? ToInt(Long(nvmeLog, "temperature"));
        var powerOnHours = Long(Prop(root, "power_on_time"), "hours") ?? Long(nvmeLog, "power_on_hours");
        var powerCycles = Long(root, "power_cycle_count") ?? Long(nvmeLog, "power_cycles");
        var percentageUsed = ToInt(Long(nvmeLog, "percentage_used"));
        var mediaErrors = Long(nvmeLog, "media_errors");
        var dataUnitsWritten = Long(nvmeLog, "data_units_written");
        var criticalWarning = Long(nvmeLog, "critical_warning");
        var availableSpare = Long(nvmeLog, "available_spare");
        var availableSpareThreshold = Long(nvmeLog, "available_spare_threshold");

        long? reallocated = null, pending = null;
        if (attributes.Count > 0)
        {
            reallocated = RawValue(root, AttrReallocated);
            pending = RawValue(root, AttrPending);
        }

        // SCSI/SAS error counter log (read/write uncorrected errors).
        var errorLog = Prop(root, "scsi_error_counter_log");
        var readErrors = Long(Prop(errorLog, "read"), "total_uncorrected_errors");
        var writeErrors = Long(Prop(errorLog, "write"), "total_uncorrected_errors");

        var smartStatus = Prop(root, "smart_status");
        bool? passed = Bool(smartStatus, "passed");

        var exitStatus = Long(Prop(root, "smartctl"), "exit_status") ?? 0;
        var messages = Messages(root);

        bool hasSmartData = passed is not null || attributes.Count > 0 || nvmeLog is not null;
        bool? smartAvailable = Bool(Prop(root, "smart_support"), "available");

        HealthVerdict verdict;
        var notes = new List<string>();

        if (!hasSmartData)
        {
            bool mentionsUsb = messages.Any(m => Contains(m, "USB") || Contains(m, "bridge"));
            bool usbSuspect = mentionsUsb
                              || StartsWith(deviceType, "sat") || StartsWith(deviceType, "usb")
                              || Contains(infoName, "USB") || Contains(protocol, "USB");
            bool openFailed = (exitStatus & ExitDeviceOpenFailed) != 0
                              || messages.Any(m => Contains(m, "Unknown USB bridge") || Contains(m, "Read Device Identity failed"));

            if (usbSuspect && (openFailed || smartAvailable == false || mentionsUsb))
            {
                verdict = HealthVerdict.NotAvailableThroughAdapter;
                notes.Add(AdapterNote);
            }
            else
            {
                verdict = HealthVerdict.Unknown;
                notes.Add(smartAvailable == false
                    ? "The drive does not report SMART data."
                    : FirstError(messages) ?? "smartctl returned no SMART data for this drive.");
            }
        }
        else
        {
            var failingAttributes = attributes.Where(a => a.FailingNow).ToList();
            if (passed == false)
            {
                notes.Add("The drive's SMART self-assessment reports FAILED. Back up your data now.");
            }

            if (failingAttributes.Count > 0)
            {
                notes.Add("Failing attribute(s): " + string.Join(", ", failingAttributes.Select(a => a.Name)) + ".");
            }

            if (criticalWarning is > 0)
            {
                notes.Add(string.Create(CultureInfo.InvariantCulture, $"NVMe critical warning flags set (0x{criticalWarning.Value:X2})."));
            }

            bool failing = passed == false || failingAttributes.Count > 0 || criticalWarning is > 0;

            var warnings = new List<string>();
            if (reallocated is > 0)
            {
                warnings.Add(string.Create(CultureInfo.InvariantCulture, $"{reallocated} reallocated sector(s)."));
            }

            if (pending is > 0)
            {
                warnings.Add(string.Create(CultureInfo.InvariantCulture, $"{pending} pending sector(s)."));
            }

            if (percentageUsed >= WornPercentageThreshold)
            {
                warnings.Add(string.Create(CultureInfo.InvariantCulture, $"Wear level {percentageUsed}% of rated endurance used."));
            }

            if (availableSpare is not null && availableSpareThreshold is not null && availableSpare < availableSpareThreshold)
            {
                warnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"Available spare {availableSpare}% is below the threshold of {availableSpareThreshold}%."));
            }

            if (mediaErrors is > 0)
            {
                warnings.Add(string.Create(CultureInfo.InvariantCulture, $"{mediaErrors} media/data integrity error(s)."));
            }

            notes.AddRange(warnings);

            verdict = failing ? HealthVerdict.Failing
                : warnings.Count > 0 ? HealthVerdict.Warning
                : passed == true ? HealthVerdict.Healthy
                : HealthVerdict.Unknown;
        }

        return new SmartDiskHealth(
            diskNumber,
            model,
            serial,
            SmartSource.Smartctl,
            verdict,
            temperature,
            powerOnHours,
            powerCycles,
            percentageUsed,
            mediaErrors,
            reallocated,
            pending,
            readErrors,
            writeErrors,
            attributes,
            notes.Count > 0 ? string.Join(" ", notes) : null)
        {
            DataWrittenBytes = NvmeDataUnitsToBytes(dataUnitsWritten),
        };
    }

    /// <summary>NVMe data units are 1000 blocks of 512 bytes; saturates instead of overflowing.</summary>
    public static long? NvmeDataUnitsToBytes(long? units) =>
        units is { } u and >= 0 ? (u > long.MaxValue / 512_000 ? long.MaxValue : u * 512_000) : null;

    /// <summary>Parses the output of <c>smartctl --json --scan-open</c>.</summary>
    public static IReadOnlyList<SmartctlDevice> ParseScan(string json)
    {
        using var doc = ParseDocument(json);
        var devices = Prop(doc.RootElement, "devices");
        if (devices is not { ValueKind: JsonValueKind.Array } array)
        {
            return [];
        }

        var result = new List<SmartctlDevice>();
        foreach (var item in array.EnumerateArray())
        {
            var name = Str(item, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            result.Add(new SmartctlDevice(name, Str(item, "type") ?? "auto", Str(item, "info_name"), Str(item, "protocol")));
        }

        return result;
    }

    private static JsonDocument ParseDocument(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            return JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException("smartctl output is not valid JSON.", ex);
        }
    }

    private static List<SmartAttribute> ParseAttributes(JsonElement? table)
    {
        var list = new List<SmartAttribute>();
        if (table is not { ValueKind: JsonValueKind.Array } array)
        {
            return list;
        }

        foreach (var row in array.EnumerateArray())
        {
            var id = ToInt(Long(row, "id"));
            if (id is null)
            {
                continue;
            }

            var raw = Prop(row, "raw");
            var rawString = Str(raw, "string") ?? Long(raw, "value")?.ToString(CultureInfo.InvariantCulture);
            var whenFailed = Str(row, "when_failed");

            list.Add(new SmartAttribute(
                id.Value,
                Str(row, "name") ?? "Unknown_Attribute",
                ToInt(Long(row, "value")),
                ToInt(Long(row, "worst")),
                ToInt(Long(row, "thresh")),
                rawString?.Trim(),
                // smartctl uses "now" (failing now), "past" (failed in the past, not now) or "".
                string.Equals(whenFailed, "now", StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(whenFailed) && !string.Equals(whenFailed, "past", StringComparison.OrdinalIgnoreCase))));
        }

        return list;
    }

    private static long? RawValue(JsonElement root, int attributeId)
    {
        var table = Prop(Prop(root, "ata_smart_attributes"), "table");
        if (table is not { ValueKind: JsonValueKind.Array } array)
        {
            return null;
        }

        foreach (var row in array.EnumerateArray())
        {
            if (Long(row, "id") == attributeId)
            {
                var raw = Prop(row, "raw");
                // Some vendors pack extra data into the high bytes of the raw value; the low 32 bits are the count.
                var value = Long(raw, "value");
                return value is > uint.MaxValue ? value & 0xFFFF_FFFF : value;
            }
        }

        return null;
    }

    private static List<string> Messages(JsonElement root)
    {
        var list = new List<string>();
        if (Prop(Prop(root, "smartctl"), "messages") is { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var m in array.EnumerateArray())
            {
                if (Str(m, "string") is { } s)
                {
                    list.Add(s);
                }
            }
        }

        return list;
    }

    private static string? FirstError(List<string> messages) => messages.FirstOrDefault();

    private static JsonElement? Prop(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value
            : null;

    private static string? Str(JsonElement? element, string name) =>
        Prop(element, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() is { Length: > 0 } s ? s.Trim() : null : null;

    private static long? Long(JsonElement? element, string name)
    {
        if (Prop(element, name) is not { } v)
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt64(out var l) => l,
            JsonValueKind.Number when v.TryGetDouble(out var d) && d is >= long.MinValue and <= long.MaxValue => (long)d,
            JsonValueKind.String when long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) => s,
            _ => null,
        };
    }

    private static bool? Bool(JsonElement? element, string name) => Prop(element, name) switch
    {
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        _ => null,
    };

    private static int? ToInt(long? value) => value is >= int.MinValue and <= int.MaxValue ? (int)value.Value : null;

    private static bool Contains(string? haystack, string needle) =>
        haystack is not null && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static bool StartsWith(string? value, string prefix) =>
        value is not null && value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    private static string? JoinNonEmpty(string? a, string? b) =>
        (a, b) switch
        {
            (null, null) => null,
            (null, _) => b,
            (_, null) => a,
            _ => a + " " + b,
        };
}
