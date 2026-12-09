namespace Rigvet.Core.Models;

/// <summary>
/// Wrapper written around every exported report. <see cref="Schema"/> names the JSON Schema in <c>schemas/</c>
/// (e.g. "battery"), so exported files can be validated and attached to bug reports.
/// </summary>
public sealed record ReportEnvelope<T>(
    string Schema,
    int SchemaVersion,
    string AppVersion,
    DateTimeOffset CapturedAt,
    string Os,
    string OsVersion,
    string MachineName,
    T Data)
    where T : class;
