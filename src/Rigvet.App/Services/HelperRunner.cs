using System.Text.Json;
using Rigvet.App.Localization;
using Rigvet.Core.Abstractions;
using Rigvet.Core.Helper;

namespace Rigvet.App.Services;

/// <summary>
/// Runs one command in the elevated helper: starts it (UAC prompt), runs the command, closes it. Format, Flash and
/// system-folder cleanup use this; the helper repeats every safety check on its side.
/// </summary>
public static class HelperRunner
{
    public static async Task<JsonElement?> RunAsync(AppServices services, string command, JsonElement payload,
        IProgress<HelperProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        var client = await services.Backend.Helper.StartAsync(cancellationToken).ConfigureAwait(false);
        await using (client.ConfigureAwait(false))
        {
            return await client.RunAsync(command, payload, AppServices.DryRun, progress, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A sentence for the user about why a helper operation didn't happen.</summary>
    public static string Describe(Exception ex) => ex switch
    {
        HelperLaunchException { Reason: HelperLaunchFailure.Declined } => Localizer.Instance["Helper_Declined"],
        HelperLaunchException { Reason: HelperLaunchFailure.NotSupported } => Localizer.Instance["Helper_NotSupported"],
        HelperLaunchException l => Localizer.Instance.Format("Helper_Failed", l.Message),
        HelperOperationException o => o.Message,
        OperationCanceledException => Localizer.Instance["Helper_Cancelled"],
        _ => Localizer.Instance.Format("Helper_Failed", ex.Message),
    };
}
