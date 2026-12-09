# Adding a read-only tool

A tool is one interface in Core, one implementation per OS, and one view.

1. **Model**: add records to `src/Rigvet.Core/Models/` (nullable fields for anything an OS may not report).
2. **Schema**: add `schemas/<key>.schema.json` and the key to `ReportSchemas`. Register the envelope type in the JSON source-generation context in `src/Rigvet.Core/Reports/`, and add an HTML renderer for it.
3. **Interface**: add `IMyProbe : IProbe<MyReport>` in `src/Rigvet.Core/Abstractions/Probes.cs` and a property on `IPlatformBackend`. Implement it in `UnsupportedPlatformBackend`.
4. **Windows**: implement it in `src/Rigvet.Platform.Windows`. Keep the mapping from CIM properties to the model in a pure `internal static` function and unit test it. Return `NeedsElevation` / `Unavailable` instead of throwing.
5. **UI**: add a view and view model in `src/Rigvet.App`, a tab in the top bar, and strings in all three `.resx` files.
6. **Tests**: mapper tests, a fixture in `tests/fixtures/`, and a schema validation test.

Tools that **write** to disks are different: they go through `Rigvet.Core/Safety/` and the elevated helper, and they're tested only against virtual disks (`tests/disk-sandbox/`). None exist yet; see the safety rules in [SECURITY.md](../SECURITY.md).
