using System.Text.Json;
using Rigvet.Core.Cleanup;

namespace Rigvet.Core.Tests.Cleanup;

public sealed class CleanPathsProtocolTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static CleanPathsPayload Payload(params CleanPathsCategory[] categories) => new(Now, categories);

    [Fact]
    public void Accepts_admin_categories_with_or_without_item_lists()
    {
        var item = new CleanupItem(OperatingSystem.IsWindows() ? @"C:\Windows\Temp\a.tmp" : "/w/Temp/a.tmp", 1, 1, CleanupItemKind.File);
        Assert.Null(CleanPathsProtocol.Validate(Payload(new CleanPathsCategory(CleanupCategory.WindowsTemp, null), new(CleanupCategory.ErrorReports, [item])), Now));
    }

    [Fact]
    public void Refuses_empty_unknown_non_admin_duplicate_and_stale_requests()
    {
        Assert.NotNull(CleanPathsProtocol.Validate(null, Now));
        Assert.NotNull(CleanPathsProtocol.Validate(Payload(), Now));
        Assert.NotNull(CleanPathsProtocol.Validate(Payload(new CleanPathsCategory(CleanupCategory.UserTemp, null)), Now));
        Assert.NotNull(CleanPathsProtocol.Validate(Payload(new CleanPathsCategory(CleanupCategory.RecycleBin, null)), Now));
        Assert.NotNull(CleanPathsProtocol.Validate(Payload(new CleanPathsCategory(CleanupCategory.MacLeftovers, null)), Now));
        Assert.NotNull(CleanPathsProtocol.Validate(Payload(new CleanPathsCategory((CleanupCategory)99, null)), Now));
        Assert.NotNull(CleanPathsProtocol.Validate(Payload(new CleanPathsCategory(CleanupCategory.WindowsTemp, null), new(CleanupCategory.WindowsTemp, null)), Now));
        Assert.NotNull(CleanPathsProtocol.Validate(new CleanPathsPayload(Now.AddDays(-2), [new(CleanupCategory.WindowsTemp, null)]), Now));
        Assert.NotNull(CleanPathsProtocol.Validate(new CleanPathsPayload(Now.AddHours(1), [new(CleanupCategory.WindowsTemp, null)]), Now));
    }

    [Fact]
    public void Refuses_malformed_items_and_too_many_items()
    {
        CleanPathsCategory With(CleanupItem i) => new(CleanupCategory.WindowsTemp, [i]);
        Assert.NotNull(CleanPathsProtocol.Validate(Payload(With(new("", 1, 1, CleanupItemKind.File))), Now));
        Assert.NotNull(CleanPathsProtocol.Validate(Payload(With(new("/x", -1, 1, CleanupItemKind.File))), Now));
        Assert.NotNull(CleanPathsProtocol.Validate(Payload(With(new("/x", 1, -1, CleanupItemKind.File))), Now));
        Assert.NotNull(CleanPathsProtocol.Validate(Payload(With(new("/x", 1, 1, (CleanupItemKind)7))), Now));
        var many = Enumerable.Range(0, CleanPathsProtocol.MaxItems + 1).Select(i => new CleanupItem("/x" + i, 1, 1, CleanupItemKind.File)).ToList();
        Assert.NotNull(CleanPathsProtocol.Validate(Payload(new CleanPathsCategory(CleanupCategory.WindowsTemp, many)), Now));
    }

    [Fact]
    public void Build_sends_item_lists_when_complete_and_falls_back_to_rescan_when_too_big()
    {
        using var box = new CleanupSandbox();
        for (var i = 0; i < 20; i++)
        {
            box.File(Path.Combine(box.Windows, "SoftwareDistribution", "Download", $"file-{i}.cab"));
        }

        box.File(Path.Combine(box.ProgramData, "Microsoft", "Windows", "WER", "ReportQueue", "r", "Report.wer"));
        var plan = new CleanupScanner(box.Platform).Scan(CleanupScope.Computer, null, CleanupSandbox.Cutoff, null, CancellationToken.None);
        CleanupCategory[] ids = [CleanupCategory.WindowsUpdateCache, CleanupCategory.ErrorReports, CleanupCategory.UserTemp];

        var full = CleanPathsProtocol.Build(plan, ids);
        Assert.Equal(2, full.Categories.Count); // UserTemp is not an admin category and never goes to the helper
        Assert.Equal(20, full.Categories.Single(c => c.Id == CleanupCategory.WindowsUpdateCache).Items!.Count);

        var json = JsonSerializer.SerializeToElement(full, CleanupJsonContext.Default.CleanPathsPayload);
        var back = json.Deserialize(CleanupJsonContext.Default.CleanPathsPayload)!;
        Assert.Equal(full.Cutoff, back.Cutoff);
        Assert.Equal(full.Categories[0].Items, back.Categories[0].Items);
        Assert.Contains("\"windowsUpdateCache\"", json.GetRawText(), StringComparison.OrdinalIgnoreCase);

        var small = CleanPathsProtocol.Build(plan, ids, maxBytes: 600);
        Assert.Null(small.Categories.Single(c => c.Id == CleanupCategory.WindowsUpdateCache).Items); // the largest list is dropped first
        Assert.NotNull(small.Categories.Single(c => c.Id == CleanupCategory.ErrorReports).Items);
    }

    [Fact]
    public void Helper_plan_refuses_items_outside_the_rules()
    {
        using var box = new CleanupSandbox();
        var temp = box.Dir(Path.Combine(box.Windows, "Temp"));
        var victim = box.File(Path.Combine(box.Outside, "x.txt"), 1, CleanupSandbox.Old);
        var newFile = box.File(Path.Combine(temp, "new.tmp"));
        var scanner = new CleanupScanner(box.Platform);
        var cutoff = CleanupSandbox.Cutoff;

        CleanPathsPayload P(CleanupItem i) => new(cutoff, [new(CleanupCategory.WindowsTemp, [i])]);
        var ticks = CleanupSandbox.Old.Ticks;

        Assert.Throws<CleanupPlanException>(() => scanner.PlanForHelper(P(new(victim, 1, ticks, CleanupItemKind.File)), null, CancellationToken.None));
        Assert.Throws<CleanupPlanException>(() => scanner.PlanForHelper(
            P(new(temp + Path.DirectorySeparatorChar + ".." + Path.DirectorySeparatorChar + ".." + Path.DirectorySeparatorChar + "Outside" + Path.DirectorySeparatorChar + "x.txt", 1, ticks, CleanupItemKind.File)),
            null, CancellationToken.None));
        // Windows\Temp keeps a 24-hour minimum age: a fresh file can't be listed.
        Assert.Throws<CleanupPlanException>(() => scanner.PlanForHelper(
            P(new(newFile, 10, File.GetLastWriteTimeUtc(newFile).Ticks, CleanupItemKind.File)), null, CancellationToken.None));
        Assert.True(File.Exists(victim));
    }

    [Fact]
    public void Helper_plan_with_a_list_deletes_only_listed_items_and_rescan_respects_the_cutoff()
    {
        using var box = new CleanupSandbox();
        var temp = box.Dir(Path.Combine(box.Windows, "Temp"));
        var listed = box.File(Path.Combine(temp, "listed.tmp"), 5, CleanupSandbox.Old);
        var unlisted = box.File(Path.Combine(temp, "unlisted.tmp"), 5, CleanupSandbox.Old);
        var scanner = new CleanupScanner(box.Platform);
        var executor = new CleanupExecutor(box.Platform);
        var cutoff = DateTimeOffset.UtcNow;

        var withList = new CleanPathsPayload(cutoff, [new(CleanupCategory.WindowsTemp, [new(listed, 5, File.GetLastWriteTimeUtc(listed).Ticks, CleanupItemKind.File)])]);
        executor.Execute(scanner.PlanForHelper(withList, null, CancellationToken.None), [CleanupCategory.WindowsTemp], false, null, CancellationToken.None);
        Assert.False(File.Exists(listed));
        Assert.True(File.Exists(unlisted));

        // Rescan form: written after the cutoff (minus the 24-hour minimum age) stays.
        var recent = box.File(Path.Combine(temp, "recent.tmp"), 5, cutoff.UtcDateTime.AddHours(-1));
        var rescan = new CleanPathsPayload(cutoff, [new(CleanupCategory.WindowsTemp, null)]);
        var r = executor.Execute(scanner.PlanForHelper(rescan, null, CancellationToken.None), [CleanupCategory.WindowsTemp], false, null, CancellationToken.None);
        Assert.Equal(1, r.Deleted);
        Assert.False(File.Exists(unlisted));
        Assert.True(File.Exists(recent));
    }
}
