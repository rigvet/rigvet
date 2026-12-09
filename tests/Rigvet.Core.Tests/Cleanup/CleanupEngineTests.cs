using Rigvet.Core.Cleanup;

namespace Rigvet.Core.Tests.Cleanup;

public sealed class CleanupEngineTests
{
    private static CleanupPlan ScanComputer(CleanupSandbox box, DateTimeOffset? cutoff = null) =>
        new CleanupScanner(box.Platform).Scan(CleanupScope.Computer, null, cutoff ?? CleanupSandbox.Cutoff, null, CancellationToken.None);

    private static CleanupPlan ScanDrive(CleanupSandbox box) =>
        new CleanupScanner(box.Platform).Scan(CleanupScope.Drive, box.Drive, CleanupSandbox.Cutoff, null, CancellationToken.None);

    private static CleanupRunResult Run(CleanupSandbox box, CleanupPlan plan, bool dryRun = false, params CleanupCategory[] ids) =>
        new CleanupExecutor(box.Platform).Execute(plan, ids, dryRun, null, CancellationToken.None);

    private static HashSet<string> Paths(CategoryPlan c) => [.. c.Items.Select(i => i.Path)];

    [Fact]
    public void User_temp_plans_only_files_older_than_a_day_and_folders_that_end_up_empty()
    {
        using var box = new CleanupSandbox();
        var old = box.File(Path.Combine(box.Temp, "old.tmp"), 100, CleanupSandbox.Old);
        var fresh = box.File(Path.Combine(box.Temp, "fresh.tmp"), 50);
        var oldDir = box.Dir(Path.Combine(box.Temp, "olddir"));
        var inOldDir = box.File(Path.Combine(oldDir, "x.log"), 7, CleanupSandbox.Old);
        var mixedDir = box.Dir(Path.Combine(box.Temp, "mixed"));
        box.File(Path.Combine(mixedDir, "keep.log"), 7);
        var oldInMixed = box.File(Path.Combine(mixedDir, "old.log"), 9, CleanupSandbox.Old);

        var plan = ScanComputer(box).Get(CleanupCategory.UserTemp)!;

        Assert.Null(plan.Problem);
        var paths = Paths(plan);
        Assert.Contains(old, paths);
        Assert.Contains(inOldDir, paths);
        Assert.Contains(oldDir, paths);
        Assert.Contains(oldInMixed, paths);
        Assert.DoesNotContain(fresh, paths);
        Assert.DoesNotContain(mixedDir, paths);
        Assert.Equal(116, plan.Bytes);
        Assert.Equal(3, plan.Files);
        Assert.Equal(1, plan.Folders);
    }

    [Fact]
    public void Executor_deletes_exactly_the_plan_and_keeps_new_files()
    {
        using var box = new CleanupSandbox();
        var crash = Path.Combine(box.Local, "CrashDumps");
        var a = box.File(Path.Combine(crash, "a.dmp"), 1000);
        var sub = box.Dir(Path.Combine(crash, "sub"));
        var b = box.File(Path.Combine(sub, "b.dmp"), 500);
        var plan = ScanComputer(box);

        // Created after the scan: not in the plan, so it stays.
        var later = box.File(Path.Combine(crash, "later.dmp"), 3);

        var result = Run(box, plan, false, CleanupCategory.CrashDumps);

        var r = Assert.Single(result.Categories);
        Assert.Equal(3, r.Deleted); // two files and the emptied folder
        Assert.Equal(1500, r.FreedBytes);
        Assert.Equal(0, r.Skipped);
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
        Assert.False(Directory.Exists(sub));
        Assert.True(File.Exists(later));
        Assert.True(Directory.Exists(crash)); // the root itself is never deleted
    }

    [Fact]
    public void Unselected_categories_are_left_alone()
    {
        using var box = new CleanupSandbox();
        var dump = box.File(Path.Combine(box.Local, "CrashDumps", "a.dmp"));
        var shader = box.File(Path.Combine(box.Local, "D3DSCache", "s.bin"));
        var plan = ScanComputer(box);

        Run(box, plan, false, CleanupCategory.ShaderCache);

        Assert.True(File.Exists(dump));
        Assert.False(File.Exists(shader));
    }

    [Fact]
    public void Changed_since_scan_is_skipped()
    {
        using var box = new CleanupSandbox();
        var crash = Path.Combine(box.Local, "CrashDumps");
        var grown = box.File(Path.Combine(crash, "grown.dmp"), 10);
        var touched = box.File(Path.Combine(crash, "touched.dmp"), 10, CleanupSandbox.Old);
        var gone = box.File(Path.Combine(crash, "gone.dmp"), 10);
        var plan = ScanComputer(box);

        File.WriteAllBytes(grown, new byte[20]);
        File.SetLastWriteTimeUtc(touched, CleanupSandbox.Old.AddMinutes(1));
        File.Delete(gone);

        var r = Assert.Single(Run(box, plan, false, CleanupCategory.CrashDumps).Categories);

        Assert.Equal(3, r.Changed);
        Assert.Equal(0, r.Deleted);
        Assert.True(File.Exists(grown));
        Assert.True(File.Exists(touched));
    }

    [Fact]
    public void Forged_items_outside_the_roots_are_rejected_and_never_touched()
    {
        using var box = new CleanupSandbox();
        var crash = box.Dir(Path.Combine(box.Local, "CrashDumps"));
        var victim = box.File(Path.Combine(box.Outside, "precious.txt"), 10);
        var victimTime = File.GetLastWriteTimeUtc(victim).Ticks;
        var info = CleanupCatalog.Get(CleanupCategory.CrashDumps);
        var category = new CategoryPlan(info, [crash], null);
        var sep = Path.DirectorySeparatorChar;
        category.Add(crash + sep + ".." + sep + ".." + sep + ".." + sep + ".." + sep + "Outside", "precious.txt", 10, victimTime, CleanupItemKind.File);
        category.Add(box.Outside, "precious.txt", 10, victimTime, CleanupItemKind.File);
        category.Add(crash, "..", 0, 0, CleanupItemKind.Directory);
        category.Add(Path.GetDirectoryName(crash)!, "CrashDumps", 0, 0, CleanupItemKind.Directory); // the root itself
        var plan = new CleanupPlan(CleanupScope.Computer, null, CleanupSandbox.Cutoff, [category]);

        var r = Assert.Single(Run(box, plan, false, CleanupCategory.CrashDumps).Categories);

        Assert.Equal(4, r.Rejected);
        Assert.Equal(0, r.Deleted);
        Assert.NotEmpty(r.Errors);
        Assert.True(File.Exists(victim));
        Assert.True(Directory.Exists(crash));
        Assert.Empty(box.Platform.Deletes);
    }

    [Fact]
    public void Folder_links_are_never_followed_only_the_link_goes()
    {
        using var box = new CleanupSandbox();
        var crash = box.Dir(Path.Combine(box.Local, "CrashDumps"));
        var target = box.Dir(Path.Combine(box.Outside, "target"));
        var precious = box.File(Path.Combine(target, "precious.txt"), 10);
        var link = CleanupSandbox.TryLinkFolder(Path.Combine(crash, "link"), target);
        Assert.SkipWhen(link is null, "Can't create a folder link here (no symlink privilege and no junctions).");

        var plan = ScanComputer(box).Get(CleanupCategory.CrashDumps)!;
        var item = Assert.Single(plan.Items);
        Assert.Equal(link, item.Path);
        Assert.Equal(CleanupItemKind.Link, item.Kind);
        Assert.DoesNotContain(plan.Items, i => i.Path.Contains("precious", StringComparison.Ordinal));

        var r = Assert.Single(Run(box, new CleanupPlan(CleanupScope.Computer, null, CleanupSandbox.Cutoff, [plan]), false, CleanupCategory.CrashDumps).Categories);

        Assert.Equal(1, r.Deleted);
        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public void A_folder_swapped_for_a_link_after_the_scan_is_not_followed()
    {
        using var box = new CleanupSandbox();
        var crash = box.Dir(Path.Combine(box.Local, "CrashDumps"));
        var sub = box.Dir(Path.Combine(crash, "sub"));
        var planned = box.File(Path.Combine(sub, "same.txt"), 10, CleanupSandbox.Old);
        var plan = ScanComputer(box);

        // Swap "sub" for a link to a folder holding a file with the same name, size and time.
        File.Delete(planned);
        Directory.Delete(sub);
        var target = box.Dir(Path.Combine(box.Outside, "swap"));
        var precious = box.File(Path.Combine(target, "same.txt"), 10, CleanupSandbox.Old);
        Assert.SkipWhen(CleanupSandbox.TryLinkFolder(sub, target) is null, "Can't create a folder link here.");

        var r = Assert.Single(Run(box, plan, false, CleanupCategory.CrashDumps).Categories);

        Assert.True(File.Exists(precious));
        Assert.Equal(0, r.FreedBytes);
        Assert.DoesNotContain(box.Platform.Deletes, d => d.EndsWith("same.txt", StringComparison.Ordinal));
    }

    [Fact]
    public void A_temp_folder_that_is_a_link_or_a_protected_folder_is_refused()
    {
        using var box = new CleanupSandbox();
        box.Platform.TempOverride = box.Profile;
        Assert.Equal(CleanupProblem.UnsafeLocation, CleanupCatalog.ResolveRoots(CleanupCategory.UserTemp, box.Platform).Problem);

        box.Platform.TempOverride = Path.GetDirectoryName(box.Windows); // contains the protected Windows folder
        Assert.Equal(CleanupProblem.UnsafeLocation, CleanupCatalog.ResolveRoots(CleanupCategory.UserTemp, box.Platform).Problem);

        var target = box.Dir(Path.Combine(box.Outside, "t"));
        var link = CleanupSandbox.TryLinkFolder(Path.Combine(box.Root, "TempLink"), target);
        Assert.SkipWhen(link is null, "Can't create a folder link here.");
        box.Platform.TempOverride = link;
        Assert.Equal(CleanupProblem.UnsafeLocation, CleanupCatalog.ResolveRoots(CleanupCategory.UserTemp, box.Platform).Problem);
    }

    [Fact]
    public void A_file_in_use_is_skipped_and_kept()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Open files only block deletion on Windows.");
        using var box = new CleanupSandbox();
        var crash = Path.Combine(box.Local, "CrashDumps");
        var locked = box.File(Path.Combine(crash, "locked.dmp"), 10);
        var free = box.File(Path.Combine(crash, "free.dmp"), 10);
        var plan = ScanComputer(box);

        CleanupCategoryResult r;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            r = Assert.Single(Run(box, plan, false, CleanupCategory.CrashDumps).Categories);
        }

        Assert.Equal(1, r.InUse);
        Assert.Equal(1, r.Deleted);
        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(free));
    }

    [Fact]
    public void Denied_and_failed_deletes_are_counted_not_thrown()
    {
        using var box = new CleanupSandbox();
        var crash = Path.Combine(box.Local, "CrashDumps");
        box.File(Path.Combine(crash, "denied.dmp"));
        box.File(Path.Combine(crash, "failed.dmp"));
        var plan = ScanComputer(box);
        box.Platform.Override = p => p.EndsWith("denied.dmp", StringComparison.Ordinal) ? DeleteOutcome.Denied : DeleteOutcome.Failed;

        var r = Assert.Single(Run(box, plan, false, CleanupCategory.CrashDumps).Categories);

        Assert.Equal(1, r.Denied);
        Assert.Equal(1, r.Failed);
        Assert.Equal(0, r.Deleted);
    }

    [Fact]
    public void Dry_run_checks_everything_and_deletes_nothing()
    {
        using var box = new CleanupSandbox();
        var a = box.File(Path.Combine(box.Local, "CrashDumps", "a.dmp"), 42);
        var plan = ScanComputer(box);

        var result = Run(box, plan, true, CleanupCategory.CrashDumps, CleanupCategory.RecycleBin);

        Assert.True(result.DryRun);
        Assert.Equal(42 + 1000, result.FreedBytes);
        Assert.True(File.Exists(a));
        Assert.Empty(box.Platform.Deletes);
        Assert.Equal(0, box.Platform.EmptyCalls);
    }

    [Fact]
    public void Browser_cache_takes_only_cache_folders_never_profile_data()
    {
        using var box = new CleanupSandbox();
        var chrome = Path.Combine(box.Local, "Google", "Chrome", "User Data");
        var cacheFile = box.File(Path.Combine(chrome, "Default", "Cache", "Cache_Data", "f_000001"), 100);
        var codeCache = box.File(Path.Combine(chrome, "Profile 1", "Code Cache", "js", "index"), 50);
        var gpu = box.File(Path.Combine(chrome, "Default", "GPUCache", "data_0"), 20);
        var cookies = box.File(Path.Combine(chrome, "Default", "Network", "Cookies"), 30);
        var history = box.File(Path.Combine(chrome, "Default", "History"), 30);
        var notProfile = box.File(Path.Combine(chrome, "Crashpad", "Cache", "Cache_Data", "x"), 30);
        var firefox = Path.Combine(box.Local, "Mozilla", "Firefox", "Profiles", "abc.default-release");
        var ffCache = box.File(Path.Combine(firefox, "cache2", "entries", "ABC"), 60);
        var ffCookies = box.File(Path.Combine(firefox, "cookies.sqlite"), 60);
        var edge = box.File(Path.Combine(box.Local, "Microsoft", "Edge", "User Data", "Default", "Cache", "Cache_Data", "e"), 5);

        var plan = ScanComputer(box).Get(CleanupCategory.BrowserCache)!;
        var paths = Paths(plan);

        Assert.Contains(cacheFile, paths);
        Assert.Contains(codeCache, paths);
        Assert.Contains(gpu, paths);
        Assert.Contains(ffCache, paths);
        Assert.Contains(edge, paths);
        Assert.DoesNotContain(cookies, paths);
        Assert.DoesNotContain(history, paths);
        Assert.DoesNotContain(notProfile, paths);
        Assert.DoesNotContain(ffCookies, paths);
        Assert.Equal(235, plan.Bytes);
    }

    [Fact]
    public void Thumbnail_cache_takes_only_top_level_thumbcache_files()
    {
        using var box = new CleanupSandbox();
        var explorer = Path.Combine(box.Local, "Microsoft", "Windows", "Explorer");
        var t1 = box.File(Path.Combine(explorer, "thumbcache_256.db"));
        var t2 = box.File(Path.Combine(explorer, "thumbcache_idx.db"));
        var icon = box.File(Path.Combine(explorer, "iconcache_16.db"));
        var nested = box.File(Path.Combine(explorer, "sub", "thumbcache_1.db"));

        var paths = Paths(ScanComputer(box).Get(CleanupCategory.ThumbnailCache)!);

        Assert.Equal([t1, t2], paths.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(icon, paths);
        Assert.DoesNotContain(nested, paths);
    }

    [Fact]
    public void Admin_categories_resolve_under_windows_and_programdata()
    {
        using var box = new CleanupSandbox();
        box.File(Path.Combine(box.Windows, "Temp", "a.tmp"), 1, CleanupSandbox.Old);
        box.File(Path.Combine(box.ProgramData, "Microsoft", "Windows", "WER", "ReportQueue", "r1", "Report.wer"), 2);
        box.File(Path.Combine(box.ProgramData, "Microsoft", "Windows", "WER", "ReportArchive", "r2", "Report.wer"), 3);
        box.File(Path.Combine(box.Windows, "SoftwareDistribution", "Download", "x.cab"), 4);

        var plan = ScanComputer(box);

        Assert.Equal(1, plan.Get(CleanupCategory.WindowsTemp)!.Bytes);
        Assert.Equal(5, plan.Get(CleanupCategory.ErrorReports)!.Bytes);
        Assert.Equal(4, plan.Get(CleanupCategory.WindowsUpdateCache)!.Bytes);
        Assert.All(CleanupCatalog.AdminCategories, c => Assert.True(c.RequiresAdmin));
        Assert.Equal([CleanupCategory.WindowsTemp, CleanupCategory.ErrorReports, CleanupCategory.WindowsUpdateCache],
            CleanupCatalog.AdminCategories.Select(c => c.Id));
    }

    [Fact]
    public void Recycle_bin_is_emptied_only_if_it_still_matches_the_scan()
    {
        using var box = new CleanupSandbox();
        var plan = ScanComputer(box);
        Assert.Equal(1000, plan.Get(CleanupCategory.RecycleBin)!.TotalBytes);

        box.Platform.RecycleBin = new RecycleBinInfo(2000, 4); // something new was deleted meanwhile
        var changed = Assert.Single(Run(box, plan, false, CleanupCategory.RecycleBin).Categories);
        Assert.Equal(CleanupProblem.RecycleBinChanged, changed.Problem);
        Assert.Equal(0, box.Platform.EmptyCalls);

        var again = ScanComputer(box);
        var ok = Assert.Single(Run(box, again, false, CleanupCategory.RecycleBin).Categories);
        Assert.Null(ok.Problem);
        Assert.Equal(4, ok.Deleted);
        Assert.Equal(2000, ok.FreedBytes);
        Assert.Equal(1, box.Platform.EmptyCalls);
    }

    [Fact]
    public void Scan_stops_at_the_item_limit_and_says_so()
    {
        using var box = new CleanupSandbox();
        for (var i = 0; i < 10; i++)
        {
            box.File(Path.Combine(box.Local, "CrashDumps", $"{i}.dmp"));
        }

        var scanner = new CleanupScanner(box.Platform) { MaxItems = 3 };
        var plan = scanner.Scan(CleanupScope.Computer, null, CleanupSandbox.Cutoff, null, CancellationToken.None).Get(CleanupCategory.CrashDumps)!;

        Assert.True(plan.Truncated);
        Assert.False(plan.IsComplete);
        Assert.Equal(3, plan.Count);
    }

    [Fact]
    public void Cancellation_stops_scan_and_execution()
    {
        using var box = new CleanupSandbox();
        var a = box.File(Path.Combine(box.Local, "CrashDumps", "a.dmp"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            new CleanupScanner(box.Platform).Scan(CleanupScope.Computer, null, CleanupSandbox.Cutoff, null, cts.Token));

        var plan = ScanComputer(box);
        var result = new CleanupExecutor(box.Platform).Execute(plan, [CleanupCategory.CrashDumps], false, null, cts.Token);
        Assert.True(result.Cancelled);
        Assert.True(File.Exists(a));
    }

    [Fact]
    public void Unsupported_platform_reports_a_problem_for_every_category()
    {
        var plan = new CleanupScanner(UnsupportedCleanupPlatform.Instance).Scan(CleanupScope.Computer, null, DateTimeOffset.UtcNow, null, CancellationToken.None);
        Assert.All(plan.Categories, c => Assert.Equal(CleanupProblem.NotSupported, c.Problem));
    }

    // ---- Portable drives ----

    [Fact]
    public void Drive_rules_find_mac_and_windows_leftovers_but_never_user_files_or_system_folders()
    {
        using var box = new CleanupSandbox();
        var d = box.Drive;
        var photo = box.File(Path.Combine(d, "photo.jpg"));
        var appleDouble = box.File(Path.Combine(d, "._photo.jpg"));
        var dsStore = box.File(Path.Combine(d, ".DS_Store"));
        var trashFile = box.File(Path.Combine(d, ".Trashes", "501", "deleted.txt"));
        var spotlight = box.File(Path.Combine(d, ".Spotlight-V100", "Store-V2", "db"));
        var nestedDouble = box.File(Path.Combine(d, "docs", "._report.pdf"));
        var report = box.File(Path.Combine(d, "docs", "report.pdf"));
        var notDouble = box.File(Path.Combine(d, "docs", "_notes.txt"));
        var thumbs = box.File(Path.Combine(d, "Thumbs.db"));
        var thumbsNested = box.File(Path.Combine(d, "docs", "thumbs.DB"));
        var eh = box.File(Path.Combine(d, "ehthumbs.db"));
        var binItem = box.File(Path.Combine(d, "$RECYCLE.BIN", "S-1-5-21-1", "$RABC123.txt"));
        var svi = box.File(Path.Combine(d, "System Volume Information", "._x"));
        var sviThumbs = box.File(Path.Combine(d, "System Volume Information", "Thumbs.db"));

        var plan = ScanDrive(box);
        var mac = Paths(plan.Get(CleanupCategory.MacLeftovers)!);
        var win = Paths(plan.Get(CleanupCategory.WindowsLeftovers)!);

        Assert.Contains(appleDouble, mac);
        Assert.Contains(dsStore, mac);
        Assert.Contains(trashFile, mac);
        Assert.Contains(Path.Combine(d, ".Trashes"), mac);
        Assert.Contains(spotlight, mac);
        Assert.Contains(nestedDouble, mac);
        Assert.Contains(thumbs, win);
        Assert.Contains(thumbsNested, win);
        Assert.Contains(eh, win);
        Assert.Contains(binItem, win);
        Assert.Contains(Path.Combine(d, "$RECYCLE.BIN", "S-1-5-21-1"), win);
        Assert.DoesNotContain(Path.Combine(d, "$RECYCLE.BIN"), win);
        Assert.Empty(mac.Intersect(win)); // disjoint categories
        foreach (var keep in new[] { photo, report, notDouble, svi, sviThumbs })
        {
            Assert.DoesNotContain(keep, mac);
            Assert.DoesNotContain(keep, win);
        }

        var result = Run(box, plan, false, CleanupCategory.MacLeftovers, CleanupCategory.WindowsLeftovers);
        Assert.Equal(0, result.Skipped);
        Assert.False(File.Exists(appleDouble));
        Assert.False(Directory.Exists(Path.Combine(d, ".Trashes")));
        Assert.False(File.Exists(binItem));
        Assert.True(Directory.Exists(Path.Combine(d, "$RECYCLE.BIN")));
        Assert.True(File.Exists(photo));
        Assert.True(File.Exists(report));
        Assert.True(File.Exists(notDouble));
        Assert.True(File.Exists(svi));
        Assert.True(File.Exists(sviThumbs));
    }

    [Fact]
    public void Empty_folders_are_only_truly_empty_ones_outside_system_folders()
    {
        using var box = new CleanupSandbox();
        var d = box.Drive;
        var a = box.Dir(Path.Combine(d, "a"));
        var ab = box.Dir(Path.Combine(a, "b"));
        var c = box.Dir(Path.Combine(d, "c"));
        box.File(Path.Combine(c, "file.txt"));
        var cEmpty = box.Dir(Path.Combine(c, "empty"));
        var svi = box.Dir(Path.Combine(d, "System Volume Information", "empty"));
        var bin = box.Dir(Path.Combine(d, "$RECYCLE.BIN", "S-1"));
        var trash = box.Dir(Path.Combine(d, ".Trashes"));

        var plan = ScanDrive(box).Get(CleanupCategory.EmptyFolders)!;
        var paths = Paths(plan);

        Assert.Equal(new[] { a, ab, cEmpty }.Order(StringComparer.Ordinal), paths.Order(StringComparer.Ordinal));
        Assert.Equal(3, plan.Folders);

        // A file appears in "a/b" after the scan: neither it nor its parents go.
        var late = box.File(Path.Combine(ab, "late.txt"));
        Run(box, new CleanupPlan(CleanupScope.Drive, d, CleanupSandbox.Cutoff, [plan]), false, CleanupCategory.EmptyFolders);

        Assert.True(File.Exists(late));
        Assert.True(Directory.Exists(a));
        Assert.False(Directory.Exists(cEmpty));
        Assert.True(Directory.Exists(c));
        Assert.True(Directory.Exists(svi));
        Assert.True(Directory.Exists(bin));
        Assert.True(Directory.Exists(trash));
    }

    [Fact]
    public void The_system_drive_or_a_drive_holding_protected_folders_is_refused()
    {
        using var box = new CleanupSandbox();
        Assert.Equal(CleanupProblem.SystemDrive, CleanupCatalog.ResolveRoots(CleanupCategory.MacLeftovers, box.Platform, box.Windows).Problem);
        Assert.Equal(CleanupProblem.SystemDrive, CleanupCatalog.ResolveRoots(CleanupCategory.MacLeftovers, box.Platform, box.Root).Problem);
        Assert.Equal(CleanupProblem.DriveUnavailable,
            CleanupCatalog.ResolveRoots(CleanupCategory.MacLeftovers, box.Platform, Path.Combine(box.Root, "missing")).Problem);
        Assert.Equal(CleanupProblem.DriveUnavailable, CleanupCatalog.ResolveRoots(CleanupCategory.MacLeftovers, box.Platform, null).Problem);
        Assert.Null(CleanupCatalog.ResolveRoots(CleanupCategory.MacLeftovers, box.Platform, box.Drive).Problem);
    }

    [Fact]
    public void Drive_rules_match_names_case_insensitively_where_windows_does()
    {
        var mac = DriveRules.Mac;
        Assert.True(mac.AllowsFile(["._a"]));
        Assert.True(mac.AllowsFile(["dir", ".ds_store"]));
        Assert.False(mac.AllowsFile(["._"]));
        Assert.False(mac.AllowsFile(["a._b"]));
        Assert.False(mac.AllowsFile(["system volume information", "._a"]));
        Assert.True(mac.AllowsDirectory([".trashes"]));
        Assert.False(mac.AllowsDirectory(["docs", ".Trashes"])); // only at the top of the volume
        Assert.False(DriveRules.Windows.AllowsDirectory(["$RECYCLE.BIN"]));
        Assert.True(DriveRules.Windows.AllowsDirectory(["$Recycle.Bin", "S-1"]));
        Assert.False(DriveRules.EmptyFolders.AllowsFile(["x"]));
    }
}
