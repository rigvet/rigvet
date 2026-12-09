using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Rigvet.Core.Cleanup;
using Rigvet.Core.Helper;
using Rigvet.Core.Safety;

namespace Rigvet.Platform.Windows.Cleanup;

/// <summary>
/// Elevated handler for <see cref="HelperCommands.CleanPaths"/>: cleans the administrator categories (Windows temp, error
/// reports, Windows Update download cache). Trusts nothing from the app: validates the payload, accepts only the admin
/// category ids, resolves every root itself, re-checks each listed item against those roots and the category rules (or
/// re-scans with the same rules and cutoff when no list was sent; see <see cref="CleanPathsPayload"/>), then runs the same
/// executor as the app. Honours dry run and cancellation, and writes one audit line per category.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")]
internal sealed class CleanPathsHandler : IHelperCommandHandler
{
    private const string Action = "clean";

    private readonly AuditLog _audit;
    private readonly ICleanupPlatform _platform;
    private readonly Func<DateTimeOffset> _clock;

    public CleanPathsHandler(AuditLog audit) : this(audit, new WindowsCleanupPlatform(), null)
    {
    }

    /// <summary>Test only: a platform whose folders point at temp directories, and a fixed clock.</summary>
    internal CleanPathsHandler(AuditLog audit, ICleanupPlatform platform, Func<DateTimeOffset>? clock)
    {
        _audit = audit;
        _platform = platform;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string Command => HelperCommands.CleanPaths;

    public Task<JsonElement?> HandleAsync(HelperRequest request, IHelperReporter reporter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reporter);
        var dryRun = request.DryRun;

        CleanPathsPayload? payload;
        try
        {
            payload = request.Payload?.Deserialize(CleanupJsonContext.Default.CleanPathsPayload);
        }
        catch (JsonException)
        {
            payload = null;
        }

        if (CleanPathsProtocol.Validate(payload, _clock()) is { } invalid)
        {
            Refuse("request", dryRun, invalid);
        }

        var target = string.Join(",", payload!.Categories.Select(c => c.Id.ToString()));
        var mode = string.Join(",", payload.Categories.Select(c => c.Items is null ? $"{c.Id}=rescan" : $"{c.Id}={c.Items.Count} items"));
        _audit.Append(new AuditEntry(_clock(), Action, null, target, "started", dryRun, mode));

        CleanupPlan plan;
        try
        {
            plan = new CleanupScanner(_platform).PlanForHelper(payload, null, cancellationToken);
        }
        catch (CleanupPlanException ex)
        {
            Refuse(target, dryRun, "The cleanup list doesn't match the allowed folders: " + ex.Message);
            throw; // unreachable
        }
        catch (OperationCanceledException)
        {
            _audit.Append(new AuditEntry(_clock(), Action, null, target, "cancelled", dryRun, "while scanning"));
            throw;
        }

        foreach (var c in plan.Categories)
        {
            reporter.Log(string.Create(CultureInfo.InvariantCulture,
                $"{c.Id}: {c.Files} files, {c.Bytes} bytes planned{(c.Problem is { } p ? $" ({p})" : "")}{(dryRun ? " [dry run]" : "")}"));
        }

        var progress = new Progress(reporter);
        var result = new CleanupExecutor(_platform).Execute(plan, payload.Categories.Select(c => c.Id), dryRun, progress, cancellationToken);

        foreach (var r in result.Categories)
        {
            var detail = string.Create(CultureInfo.InvariantCulture,
                $"deleted {r.Deleted}, freed {r.FreedBytes} bytes, in use {r.InUse}, denied {r.Denied}, changed {r.Changed}, rejected {r.Rejected}, failed {r.Failed}{(r.Problem is { } p ? ", problem " + p : "")}");
            var outcome = r.Problem is not null || r.Rejected > 0 ? "failed" : result.Cancelled ? "cancelled" : "ok";
            _audit.Append(new AuditEntry(_clock(), Action, null, r.Id.ToString(), outcome, dryRun, detail));
            reporter.Log($"{r.Id}: {detail}");
        }

        if (result.Cancelled)
        {
            _audit.Append(new AuditEntry(_clock(), Action, null, target, "cancelled", dryRun));
        }

        reporter.Progress(1);
        return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(result, CleanupJsonContext.Default.CleanupRunResult));
    }

    private void Refuse(string target, bool dryRun, string reason)
    {
        _audit.Append(new AuditEntry(_clock(), Action, null, target, "refused", dryRun, reason));
        throw new HelperCommandException(reason);
    }

    private sealed class Progress(IHelperReporter reporter) : IProgress<CleanupRunProgress>
    {
        public void Report(CleanupRunProgress value) => reporter.Progress(value.Fraction, value.Category.ToString());
    }
}
