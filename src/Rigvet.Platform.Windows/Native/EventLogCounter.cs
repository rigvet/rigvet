using System.Runtime.Versioning;
using global::Windows.Win32;
using global::Windows.Win32.Foundation;
using global::Windows.Win32.System.EventLog;

namespace Rigvet.Platform.Windows.Native;

/// <summary>Counts events with the Windows Event Log API (wevtapi) — avoids a package dependency for EventLogReader.</summary>
[SupportedOSPlatform("windows6.0.6000")]
internal static unsafe class EventLogCounter
{
    private const uint EvtQueryChannelPath = 0x1;
    private const int BatchSize = 64;
    private const uint TimeoutMs = 2000;
    private const int MaxCount = 10_000;

    /// <summary>XPath for display driver resets ("Display driver … stopped responding and has successfully recovered").</summary>
    internal static string DriverResetQuery(TimeSpan window) =>
        $"*[System[Provider[@Name='Display'] and (EventID=4101) and TimeCreated[timediff(@SystemTime) <= {(long)window.TotalMilliseconds}]]]";

    /// <summary>Number of matching events in <paramref name="channel"/>, or null if the log can't be queried.</summary>
    public static int? Count(string channel, string xpath, CancellationToken ct)
    {
        EVT_HANDLE query;
        fixed (char* c = channel)
        fixed (char* q = xpath)
        {
            query = PInvoke.EvtQuery(default, new PCWSTR(c), new PCWSTR(q), EvtQueryChannelPath);
        }

        if (query.IsNull)
        {
            return null;
        }

        try
        {
            var count = 0;
            var handles = stackalloc nint[BatchSize];
            while (count < MaxCount)
            {
                ct.ThrowIfCancellationRequested();
                uint returned = 0;
                if (!PInvoke.EvtNext(query, BatchSize, handles, TimeoutMs, 0, &returned) || returned == 0)
                {
                    break; // ERROR_NO_MORE_ITEMS (or timeout): done
                }

                for (var i = 0; i < returned; i++)
                {
                    PInvoke.EvtClose(new EVT_HANDLE(handles[i]));
                }

                count += (int)returned;
            }

            return count;
        }
        finally
        {
            PInvoke.EvtClose(query);
        }
    }
}
