using Rigvet.Core.Smart;

namespace Rigvet.Core.Tests;

public sealed class SmartctlRunnerTests
{
    [Fact]
    public void ReadArguments_AreSeparateItems()
    {
        var args = SmartctlRunner.BuildReadArguments(new SmartctlDevice("/dev/sda", "sat", "/dev/sda [SAT]", "ATA"));
        Assert.Equal(["--json", "-a", "-d", "sat", "/dev/sda"], args);
    }

    [Fact]
    public void ScanArguments() => Assert.Equal(["--json", "--scan-open"], SmartctlRunner.BuildScanArguments());

    [Theory]
    [InlineData("-x", "sat")]
    [InlineData("/dev/sda", "--set=standby,now")]
    [InlineData("", "sat")]
    [InlineData("/dev/sda", " ")]
    [InlineData("/dev/sda\n-s on", "sat")]
    public void ReadArguments_RejectOptionLikeValues(string name, string type) =>
        Assert.Throws<ArgumentException>(() => SmartctlRunner.BuildReadArguments(new SmartctlDevice(name, type, null, null)));

    [Fact]
    public void Candidates_Windows_Order()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows paths are only fully qualified on a Windows host.");
        var list = SmartctlRunner.Candidates(@"C:\app", @"C:\Program Files", @"C:\tools;relative\dir;;""C:\quoted dir""", isWindows: true).ToList();
        Assert.Equal(
        [
            Path.Combine(@"C:\app", "smartmontools", "smartctl.exe"),
            Path.Combine(@"C:\app", "smartctl.exe"),
            Path.Combine(@"C:\Program Files", "smartmontools", "bin", "smartctl.exe"),
            Path.Combine(@"C:\tools", "smartctl.exe"),
            Path.Combine(@"C:\quoted dir", "smartctl.exe"),
        ], list);
    }

    [Fact]
    public void Candidates_Unix_SkipsProgramFiles_AndUsesColon()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix paths are only fully qualified on a Unix host.");
        var list = SmartctlRunner.Candidates("/opt/rigvet", "/ignored", "/usr/sbin:/usr/bin", isWindows: false).ToList();
        Assert.Equal(["/opt/rigvet/smartmontools/smartctl", "/opt/rigvet/smartctl", "/usr/sbin/smartctl", "/usr/bin/smartctl"], list);
    }

    [Fact]
    public void Locate_ReturnsFirstExisting()
    {
        var existing = Path.Combine(@"C:\Program Files", "smartmontools", "bin", "smartctl.exe");
        var found = SmartctlRunner.Locate(@"C:\app", @"C:\Program Files", @"C:\tools", true, p => p == existing);
        Assert.Equal(existing, found);
        Assert.Null(SmartctlRunner.Locate(@"C:\app", null, null, true, _ => false));
    }

    [Fact]
    public async Task MissingExecutable_ScanReturnsEmpty_ReadReturnsNull()
    {
        var runner = new SmartctlRunner(executablePath: null);
        if (runner.IsAvailable)
        {
            return; // smartctl is installed on this machine; the "missing" path cannot be exercised here.
        }

        var ct = TestContext.Current.CancellationToken;
        Assert.Empty(await runner.ScanAsync(ct));
        Assert.Null(await runner.ReadAsync(new SmartctlDevice("/dev/sda", "ata", null, null), 0, ct));
    }
}
