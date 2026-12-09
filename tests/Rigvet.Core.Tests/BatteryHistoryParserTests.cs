using Rigvet.Core.BatteryHistory;

namespace Rigvet.Core.Tests;

public class BatteryHistoryParserTests
{
    /// <summary>Shape of a real <c>powercfg /batteryreport /xml</c> file, shortened and anonymised.</summary>
    internal const string ReportXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <BatteryReport xmlns="http://schemas.microsoft.com/battery/2012">
          <SystemInformation><ComputerName>PC</ComputerName></SystemInformation>
          <Batteries>
            <Battery>
              <Id>Primary</Id>
              <Manufacturer>Contoso</Manufacturer>
              <DesignCapacity>50000</DesignCapacity>
              <FullChargeCapacity>40000</FullChargeCapacity>
              <CycleCount>300</CycleCount>
            </Battery>
          </Batteries>
          <RecentUsage>
            <UsageEntry Timestamp="2026-11-29T10:00:00Z" Duration="0" Ac="0" EntryType="Active" ChargeCapacity="30000" FullChargeCapacity="40000" />
            <UsageEntry Timestamp="2026-11-29T12:00:00Z" Duration="0" Ac="1" EntryType="Active" ChargeCapacity="20000" FullChargeCapacity="40000" />
          </RecentUsage>
          <History>
            <HistoryEntry StartDate="2026-11-16T00:00:00Z" EndDate="2026-11-23T00:00:00Z" DesignCapacity="50000" FullChargeCapacity="41000" CycleCount="290" />
            <HistoryEntry StartDate="2026-11-09T00:00:00Z" EndDate="2026-11-16T00:00:00Z" DesignCapacity="50000" FullChargeCapacity="42000" CycleCount="280" />
            <HistoryEntry StartDate="2026-11-23T00:00:00Z" EndDate="2026-11-30T00:00:00Z" DesignCapacity="50000" FullChargeCapacity="0" CycleCount="0" />
          </History>
          <EnergyDrains>
            <Drain StartTimestamp="2026-11-29T10:00:00Z" EndTimestamp="2026-11-29T11:00:00Z" StartChargeCapacity="30000" StartFullChargeCapacity="40000" EndChargeCapacity="26000" EndFullChargeCapacity="40000" />
            <Drain StartTimestamp="2026-11-29T11:00:00Z" EndTimestamp="2026-11-29T12:00:00Z" StartChargeCapacity="26000" StartFullChargeCapacity="40000" EndChargeCapacity="24000" EndFullChargeCapacity="40000" />
            <Drain StartTimestamp="2026-11-29T13:00:00Z" EndTimestamp="2026-11-29T14:00:00Z" StartChargeCapacity="24000" StartFullChargeCapacity="40000" EndChargeCapacity="30000" EndFullChargeCapacity="40000" />
          </EnergyDrains>
        </BatteryReport>
        """;

    [Fact]
    public void Parses_capacity_history_and_drain()
    {
        var r = BatteryReportXmlParser.Parse(ReportXml)!;

        Assert.Equal(50_000, r.DesignCapacityMWh);
        Assert.Equal(40_000, r.FullChargeCapacityMWh);
        Assert.Equal(300, r.CycleCount);

        // Sorted oldest first; the entry with FullChargeCapacity 0 is skipped.
        Assert.Equal(2, r.CapacityHistory.Count);
        Assert.Equal(42_000, r.CapacityHistory[0].FullChargeCapacityMWh);
        Assert.Equal(82.0, r.CapacityHistory[1].HealthPercent!.Value, 3);
        Assert.Equal(new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero), r.CapacityHistory[1].Start);

        // Two discharge hours (6000 mWh); the charging period is ignored.
        var d = r.Drain!;
        Assert.Equal(2, d.Periods);
        Assert.Equal(2.0, d.Hours, 6);
        Assert.Equal(6_000, d.EnergyUsedMWh);
        Assert.Equal(3_000, d.AverageMilliwatts, 6);
        Assert.Equal(7.5, d.PercentPerHour!.Value, 6);
    }

    [Fact]
    public void Falls_back_to_recent_usage_without_energy_drains()
    {
        var xml = ReportXml[..ReportXml.IndexOf("<EnergyDrains>", StringComparison.Ordinal)] + "</BatteryReport>";
        var d = BatteryReportXmlParser.Parse(xml)!.Drain!;
        Assert.Equal(1, d.Periods);
        Assert.Equal(10_000, d.EnergyUsedMWh);
        Assert.Equal(5_000, d.AverageMilliwatts, 6);
    }

    [Fact]
    public void No_battery_returns_null()
    {
        const string xml = """<BatteryReport xmlns="http://schemas.microsoft.com/battery/2012"><Batteries /></BatteryReport>""";
        Assert.Null(BatteryReportXmlParser.Parse(xml));
    }

    [Fact]
    public void Keeps_only_the_most_recent_history_points()
    {
        var entries = string.Concat(Enumerable.Range(0, 40).Select(i =>
            $"""<HistoryEntry StartDate="{new DateTime(2026, 1, 1).AddDays(i * 7):yyyy-MM-dd}T00:00:00Z" EndDate="{new DateTime(2026, 1, 8).AddDays(i * 7):yyyy-MM-dd}T00:00:00Z" DesignCapacity="50000" FullChargeCapacity="{45000 - i}" />"""));
        var xml = $"""<BatteryReport><Batteries><Battery><DesignCapacity>50000</DesignCapacity></Battery></Batteries><History>{entries}</History></BatteryReport>""";

        var r = BatteryReportXmlParser.Parse(xml)!;
        Assert.Equal(BatteryReportXmlParser.MaxHistoryPoints, r.CapacityHistory.Count);
        Assert.Equal(45_000 - 39, r.CapacityHistory[^1].FullChargeCapacityMWh);
        Assert.Null(r.Drain);
    }
}
