using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Rigvet.Core.Models;

namespace Rigvet.Core.Crashes;

/// <summary>
/// Turns one rendered Windows event (the XML that <c>EvtRender</c> / <c>EventRecord.ToXml()</c> returns) into a
/// <see cref="CrashEvent"/>, or null if it isn't one of the crash sources.
/// </summary>
/// <remarks>
/// Sources: System log <c>Microsoft-Windows-WER-SystemErrorReporting</c> 1001 (bug check), <c>Microsoft-Windows-Kernel-Power</c> 41
/// (unexpected restart; carries the bug check code when there was one), <c>EventLog</c> 6008 (unexpected shutdown);
/// Application log <c>Application Error</c> 1000 and <c>Application Hang</c> 1002.
/// <c>Windows Error Reporting</c> 1001 is deliberately not used: it duplicates these events, and queued reports are re-logged
/// on every upload attempt with the upload time, so its timestamps and counts are misleading.
/// </remarks>
public static class CrashEventParser
{
    public const string SystemLog = "System";
    public const string ApplicationLog = "Application";

    /// <summary>Event log XPath for one log, newer than <paramref name="days"/> days.</summary>
    public static string Query(string log, int days)
    {
        var ms = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        var sources = log == SystemLog
            ? "(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) or " +
              "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or (Provider[@Name='EventLog'] and EventID=6008)"
            : "(Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002)";
        return $"*[System[({sources}) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
    }

    public static CrashEvent? Parse(string eventXml)
    {
        XElement root;
        try
        {
            root = XElement.Parse(eventXml);
        }
        catch (XmlException)
        {
            return null;
        }

        var system = Child(root, "System");
        if (system is null)
        {
            return null;
        }

        var provider = (string?)Child(system, "Provider")?.Attribute("Name");
        var id = Child(system, "EventID")?.Value.Trim();
        var timeText = (string?)Child(system, "TimeCreated")?.Attribute("SystemTime");
        if (!DateTimeOffset.TryParse(timeText, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time))
        {
            return null;
        }

        var data = Child(root, "EventData")?.Elements().Where(e => e.Name.LocalName == "Data").ToList() ?? [];

        switch (provider, id)
        {
            case ("Microsoft-Windows-WER-SystemErrorReporting", "1001"):
                {
                    var code = ParseBugCheckParam(Named(data, "param1") ?? At(data, 0));
                    return code is null ? null : new CrashEvent(CrashKind.BlueScreen, time, BugCheckCodes.Format(code.Value), code);
                }
            case ("Microsoft-Windows-Kernel-Power", "41"):
                {
                    // BugcheckCode is decimal (209 = 0xD1); 0 means no blue screen (power loss, hard reset, hang).
                    var code = uint.TryParse(Named(data, "BugcheckCode"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) ? c : 0;
                    return code != 0
                        ? new CrashEvent(CrashKind.BlueScreen, time, BugCheckCodes.Format(code), code)
                        : new CrashEvent(CrashKind.UnexpectedShutdown, time, null);
                }
            case ("EventLog", "6008"):
                return new CrashEvent(CrashKind.UnexpectedShutdown, time, null);
            case ("Application Error", "1000"):
                return new CrashEvent(CrashKind.AppCrash, time, AppName(Named(data, "AppName") ?? At(data, 0)),
                    Module: NullIfUnknown(Named(data, "ModuleName") ?? At(data, 3)));
            case ("Application Hang", "1002"):
                return new CrashEvent(CrashKind.AppHang, time, AppName(Named(data, "AppName") ?? At(data, 0)));
            default:
                return null;
        }
    }

    /// <summary>Parses <c>0x000000d1 (0x0, 0x2, …)</c> into the bug check code.</summary>
    internal static uint? ParseBugCheckParam(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var token = text.Trim().Split([' ', '('], 2)[0];
        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            token = token[2..];
        }

        return uint.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code) && code != 0 ? code : null;
    }

    private static string? AppName(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string? NullIfUnknown(string? s) =>
        string.IsNullOrWhiteSpace(s) || s.Trim().Equals("unknown", StringComparison.OrdinalIgnoreCase) ? null : s.Trim();

    private static XElement? Child(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    private static string? Named(List<XElement> data, string name) =>
        data.FirstOrDefault(d => (string?)d.Attribute("Name") == name)?.Value;

    private static string? At(List<XElement> data, int index) =>
        index < data.Count && data[index].Attribute("Name") is null ? data[index].Value : null;
}
