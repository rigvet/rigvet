using System.Runtime.Versioning;
using Microsoft.Management.Infrastructure;
using Microsoft.Management.Infrastructure.Options;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Cim;

/// <summary>Thin wrapper over an in-process local <see cref="CimSession"/> that flattens instances into <see cref="Row"/>s.</summary>
[SupportedOSPlatform("windows")]
internal sealed class CimQuery : IDisposable
{
    public const string Cimv2 = @"root\cimv2";
    public const string Wmi = @"root\wmi";
    public const string Storage = @"root\Microsoft\Windows\Storage";
    public const string StandardCimv2 = @"root\StandardCimv2";

    private readonly CimSession _session;
    private readonly CancellationToken _ct;

    public CimQuery(CancellationToken ct)
    {
        _ct = ct;
        _session = CimSession.Create(null);
    }

    public CimSession Session => _session;

    public CimOperationOptions Options() => new() { CancellationToken = _ct };

    /// <summary>Runs a WQL query. Throws <see cref="CimException"/> on failure.</summary>
    public List<Row> Query(string ns, string wql)
    {
        _ct.ThrowIfCancellationRequested();
        var rows = new List<Row>();
        using var options = Options();
        foreach (var instance in _session.QueryInstances(ns, "WQL", wql, options))
        {
            using (instance)
            {
                rows.Add(ToRow(instance));
            }
        }

        return rows;
    }

    /// <summary>Runs a WQL query; on any CIM failure returns an empty list and the error (for field-by-field degradation).</summary>
    public List<Row> TryQuery(string ns, string wql, out CimException? error)
    {
        try
        {
            error = null;
            return Query(ns, wql);
        }
        catch (CimException ex)
        {
            error = ex;
            return [];
        }
    }

    public List<Row> TryQuery(string ns, string wql) => TryQuery(ns, wql, out _);

    public static Row ToRow(CimInstance instance)
    {
        var row = new Row();
        foreach (var p in instance.CimInstanceProperties)
        {
            row[p.Name] = p.Value;
        }

        return row;
    }

    public void Dispose() => _session.Dispose();
}

/// <summary>Runs a blocking probe body on the thread pool and maps expected failures to a <see cref="ProbeStatus"/>.</summary>
[SupportedOSPlatform("windows")]
internal static class ProbeRunner
{
    public static Task<ProbeResult<T>> RunAsync<T>(string what, Func<CancellationToken, ProbeResult<T>> body, CancellationToken ct)
        where T : class
        => Task.Run(() =>
        {
            try
            {
                return body(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (CimException ex)
            {
                return FromCimException<T>(what, ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                return ProbeResult<T>.NeedsElevation($"{what}: {ex.Message}");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return ProbeResult<T>.Error($"{what} failed: {ex.GetType().Name}: {ex.Message}");
            }
        }, ct);

    public static ProbeResult<T> FromCimException<T>(string what, CimException ex)
        where T : class
        => Classify(ex.NativeErrorCode) switch
        {
            ProbeStatus.NeedsElevation => ProbeResult<T>.NeedsElevation($"{what} requires administrator rights ({ex.Message.Trim()})."),
            ProbeStatus.Unavailable => ProbeResult<T>.Unavailable($"{what} is not available on this system ({ex.Message.Trim()})."),
            _ => ProbeResult<T>.Error($"{what} failed: {ex.NativeErrorCode}: {ex.Message.Trim()}"),
        };

    internal static ProbeStatus Classify(NativeErrorCode code) => code switch
    {
        NativeErrorCode.AccessDenied => ProbeStatus.NeedsElevation,
        NativeErrorCode.InvalidNamespace or NativeErrorCode.InvalidClass or NativeErrorCode.NotFound or NativeErrorCode.NotSupported => ProbeStatus.Unavailable,
        _ => ProbeStatus.Error,
    };
}
