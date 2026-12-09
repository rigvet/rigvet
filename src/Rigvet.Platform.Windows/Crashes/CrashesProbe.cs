using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.System.EventLog;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Crashes;
using Rigvet.Core.Models;
using Rigvet.Platform.Windows.Cim;

namespace Rigvet.Platform.Windows.Crashes;

/// <summary>Blue screens, unexpected shutdowns and app crashes from the System and Application logs (no admin needed).</summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed class CrashesProbe : IProbe<CrashReport>
{
    public Task<ProbeResult<CrashReport>> GetAsync(CancellationToken cancellationToken = default) =>
        ProbeRunner.RunAsync("Crash history", ct =>
        {
            var days = CrashGrouper.DefaultDays;
            var system = EventLogXmlReader.Read(CrashEventParser.SystemLog, CrashEventParser.Query(CrashEventParser.SystemLog, days), CrashGrouper.MaxEventsPerLog, ct);
            var app = EventLogXmlReader.Read(CrashEventParser.ApplicationLog, CrashEventParser.Query(CrashEventParser.ApplicationLog, days), CrashGrouper.MaxEventsPerLog, ct);
            if (system is null && app is null)
            {
                return ProbeResult<CrashReport>.Unavailable("The System and Application event logs could not be queried.");
            }

            return ProbeResult<CrashReport>.Ok(Map(system, app, days));
        }, cancellationToken);

    /// <summary>Rendered event XML from both logs → grouped report (pure, unit-tested).</summary>
    internal static CrashReport Map(EventLogXmlReader.Batch? system, EventLogXmlReader.Batch? app, int days)
    {
        var xml = (system?.Events ?? []).Concat(app?.Events ?? []);
        var events = xml.Select(CrashEventParser.Parse).OfType<CrashEvent>();
        return CrashGrouper.Build(events, days, system?.Truncated == true || app?.Truncated == true);
    }
}

/// <summary>Reads events as XML with the Windows Event Log API (wevtapi), newest first.</summary>
[SupportedOSPlatform("windows6.0.6000")]
internal static unsafe class EventLogXmlReader
{
    internal sealed record Batch(IReadOnlyList<string> Events, bool Truncated);

    private const uint EvtQueryChannelPath = 0x1;
    private const uint EvtQueryReverseDirection = 0x200;
    private const uint EvtRenderEventXml = 1;
    private const int BatchSize = 32;
    private const int ErrorInsufficientBuffer = 122;
    private const uint TimeoutMs = 2000;

    /// <summary>Up to <paramref name="max"/> events, or null if the log can't be queried.</summary>
    public static Batch? Read(string channel, string xpath, int max, CancellationToken ct)
    {
        EVT_HANDLE query;
        fixed (char* c = channel)
        fixed (char* q = xpath)
        {
            query = PInvoke.EvtQuery(default, new PCWSTR(c), new PCWSTR(q), EvtQueryChannelPath | EvtQueryReverseDirection);
        }

        if (query.IsNull)
        {
            return null;
        }

        var events = new List<string>();
        var truncated = false;
        var buffer = new char[4096];
        try
        {
            var handles = stackalloc nint[BatchSize];
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                uint returned = 0;
                if (!PInvoke.EvtNext(query, BatchSize, handles, TimeoutMs, 0, &returned) || returned == 0)
                {
                    break; // ERROR_NO_MORE_ITEMS (or timeout): done
                }

                for (var i = 0; i < returned; i++)
                {
                    var handle = new EVT_HANDLE(handles[i]);
                    try
                    {
                        if (events.Count >= max)
                        {
                            truncated = true;
                        }
                        else if (Render(handle, ref buffer) is { } xml)
                        {
                            events.Add(xml);
                        }
                    }
                    finally
                    {
                        PInvoke.EvtClose(handle);
                    }
                }

                if (truncated)
                {
                    break;
                }
            }
        }
        finally
        {
            PInvoke.EvtClose(query);
        }

        return new Batch(events, truncated);
    }

    private static string? Render(EVT_HANDLE handle, ref char[] buffer)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            uint used = 0, props = 0;
            fixed (char* b = buffer)
            {
                if (PInvoke.EvtRender(default, handle, EvtRenderEventXml, (uint)(buffer.Length * sizeof(char)), b, &used, &props))
                {
                    // used is in bytes and includes the terminating NUL.
                    var chars = (int)(used / sizeof(char));
                    return new string(buffer, 0, Math.Max(0, chars - 1));
                }
            }

            if (Marshal.GetLastPInvokeError() != ErrorInsufficientBuffer)
            {
                return null;
            }

            buffer = new char[(used / sizeof(char)) + 1];
        }

        return null;
    }
}
