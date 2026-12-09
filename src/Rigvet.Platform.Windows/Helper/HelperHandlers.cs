using System.Runtime.Versioning;
using Rigvet.Core.Helper;
using Rigvet.Core.Safety;
using Rigvet.Platform.Windows.Cleanup;
using Rigvet.Platform.Windows.Flash;
using Rigvet.Platform.Windows.Format;

namespace Rigvet.Platform.Windows.Helper;

/// <summary>The helper's command handlers. Adding a command means adding it to <see cref="HelperCommands"/> and here.</summary>
[SupportedOSPlatform("windows6.0.6000")]
internal static class HelperHandlers
{
    public static IReadOnlyList<IHelperCommandHandler> Create(AuditLog audit) =>
    [
        new FormatDiskHandler(audit),
        new FlashImageHandler(audit),
        new CleanPathsHandler(audit),
    ];
}
