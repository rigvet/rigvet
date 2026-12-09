using System.Runtime.Versioning;
using global::Windows.Wdk;
using global::Windows.Wdk.Graphics.Direct3D;
using Rigvet.Core.Models;

namespace Rigvet.Platform.Windows.Sensors;

/// <summary>
/// GPU temperatures from the graphics driver's adapter performance data (<c>D3DKMTQueryAdapterInfo</c> with
/// <c>KMTQAITYPE_ADAPTERPERFDATA</c>, WDDM 2.4+): the same source as Task Manager. No admin rights. Drivers that don't fill it
/// in report 0, which is treated as "not available".
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal static unsafe class GpuTemperatureReader
{
    public static List<TemperatureReading> Read()
    {
        var result = new List<TemperatureReading>();
        var enumArgs = default(D3DKMT_ENUMADAPTERS2);
        if (PInvoke.D3DKMTEnumAdapters2(ref enumArgs).Value < 0 || enumArgs.NumAdapters == 0)
        {
            return result;
        }

        var adapters = new D3DKMT_ADAPTERINFO[enumArgs.NumAdapters];
        fixed (D3DKMT_ADAPTERINFO* p = adapters)
        {
            enumArgs.pAdapters = p;
            if (PInvoke.D3DKMTEnumAdapters2(ref enumArgs).Value < 0)
            {
                return result;
            }
        }

        var count = (int)Math.Min(enumArgs.NumAdapters, (uint)adapters.Length);
        try
        {
            for (var i = 0; i < count; i++)
            {
                var perf = new D3DKMT_ADAPTER_PERFDATA { PhysicalAdapterIndex = 0 };
                if (!Query(adapters[i].hAdapter, KMTQUERYADAPTERINFOTYPE.KMTQAITYPE_ADAPTERPERFDATA, &perf, (uint)sizeof(D3DKMT_ADAPTER_PERFDATA))
                    || SensorMath.DeciCelsiusToCelsius(perf.Temperature) is not { } celsius
                    || !TemperatureThresholds.IsPlausible(celsius))
                {
                    continue;
                }

                var reg = default(D3DKMT_ADAPTERREGISTRYINFO);
                var name = Query(adapters[i].hAdapter, KMTQUERYADAPTERINFOTYPE.KMTQAITYPE_ADAPTERREGISTRYINFO, &reg, (uint)sizeof(D3DKMT_ADAPTERREGISTRYINFO))
                    ? Text(reg.AdapterString.AsReadOnlySpan())
                    : null;
                result.Add(new TemperatureReading(SensorKind.Gpu, name ?? "GPU", SensorSource.GpuDriver, celsius));
            }
        }
        finally
        {
            for (var i = 0; i < count; i++)
            {
                PInvoke.D3DKMTCloseAdapter(new D3DKMT_CLOSEADAPTER { hAdapter = adapters[i].hAdapter });
            }
        }

        return result;
    }

    private static bool Query(uint adapter, KMTQUERYADAPTERINFOTYPE type, void* data, uint size)
    {
        var q = new D3DKMT_QUERYADAPTERINFO { hAdapter = adapter, Type = type, pPrivateDriverData = data, PrivateDriverDataSize = size };
        return PInvoke.D3DKMTQueryAdapterInfo(ref q).Value >= 0;
    }

    private static string? Text(ReadOnlySpan<char> span)
    {
        var end = span.IndexOf('\0');
        var s = (end >= 0 ? span[..end] : span).ToString().Trim();
        return s.Length == 0 ? null : s;
    }
}
