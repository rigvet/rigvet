using Rigvet.App.Localization;
using Rigvet.App.Services;
using Rigvet.Core.Network;

namespace Rigvet.App.ViewModels;

/// <summary>Network adapters as cards: kind, state, link speed, MAC, addresses, gateway and DNS. Read-only, nothing is sent.</summary>
public sealed class NetworkAdaptersViewModel : CardsPageViewModel
{
    private IReadOnlyList<NetworkAdapterInfo> _adapters = [];

    public NetworkAdaptersViewModel(AppServices services) : base(services, PageKind.NetworkAdapters)
    {
    }

    protected override string TitleKey => "Adapters_Title";

    public override string? Subtitle => L["Adapters_Subtitle"];

    protected override async Task LoadAsync(CancellationToken cancellationToken)
    {
        _adapters = await Task.Run(NetworkAdapterReader.Read, cancellationToken);
        Rebuild();
    }

    protected override void Rebuild() => Cards = [.. _adapters.Select(ToCard)];

    private static ReportCard ToCard(NetworkAdapterInfo a)
    {
        static string List(IReadOnlyList<string> values) => values.Count == 0 ? Fmt.Missing : string.Join("\n", values);

        var kind = L[a.Kind switch
        {
            AdapterKind.Ethernet => "Adapters_KindEthernet",
            AdapterKind.WiFi => "Adapters_KindWiFi",
            AdapterKind.MobileBroadband => "Adapters_KindMobile",
            _ => "Adapters_KindOther",
        }];
        List<ReportField> fields =
        [
            new(L["Adapters_Description"], Fmt.Text(a.Description)),
            new(L["Adapters_LinkSpeed"], Fmt.LinkSpeed(a.SpeedBitsPerSecond)),
            new(L["Adapters_Mac"], Fmt.Text(a.MacAddress)),
        ];
        if (a.IsUp)
        {
            fields.Add(new(L["Adapters_IPv4"], List(a.IPv4)));
            fields.Add(new(L["Adapters_IPv6"], List(a.IPv6)));
            fields.Add(new(L["Adapters_Gateway"], List(a.Gateways)));
            fields.Add(new(L["Adapters_Dns"], List(a.DnsServers)));
            if (a.DnsSuffix is { } suffix)
            {
                fields.Add(new(L["Adapters_DnsSuffix"], suffix));
            }
        }

        return new ReportCard(a.Name, fields,
            [new Badge(kind), new Badge(L[a.IsUp ? "Adapters_Connected" : "Adapters_Disconnected"], a.IsUp ? Tone.Success : Tone.Muted)]);
    }
}
