using Rigvet.Core.Abstractions;
using Rigvet.Core.Helper;
using Rigvet.Core.Tests.Fakes;

namespace Rigvet.Core.Tests;

/// <summary>The store (limited) edition's backend: everything passes through except elevation and the helper.</summary>
public sealed class LimitedEditionTests
{
    private sealed class WorkingHelper : IHelperLauncher
    {
        public int Starts { get; private set; }
        public bool IsSupported => true;

        public Task<HelperClient> StartAsync(CancellationToken cancellationToken = default)
        {
            Starts++;
            throw new InvalidOperationException("The limited backend must never get here.");
        }
    }

    [Theory]
    [InlineData(null, AppEdition.Full)]
    [InlineData("", AppEdition.Full)]
    [InlineData("Full", AppEdition.Full)]
    [InlineData("Limited", AppEdition.Limited)]
    [InlineData(" limited ", AppEdition.Limited)]
    [InlineData("Store", AppEdition.Full)]
    public void Parse_IsStrict_AndDefaultsToFull(string? value, AppEdition expected) => Assert.Equal(expected, AppEditionExtensions.Parse(value));

    [Fact]
    public void OnlyFull_AllowsElevationAndSelfUpdate()
    {
        Assert.True(AppEdition.Full.AllowsElevation());
        Assert.True(AppEdition.Full.AllowsSelfUpdate());
        Assert.False(AppEdition.Limited.AllowsElevation());
        Assert.False(AppEdition.Limited.AllowsSelfUpdate());
    }

    [Fact]
    public async Task LimitedBackend_RefusesTheHelper_EvenIfTheOsHasOne()
    {
        var helper = new WorkingHelper();
        var limited = new LimitedPlatformBackend(new FakeBackend { Helper = helper });

        Assert.False(limited.Helper.IsSupported);
        var ex = await Assert.ThrowsAsync<HelperLaunchException>(() => limited.Helper.StartAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HelperLaunchFailure.NotSupported, ex.Reason);
        Assert.Equal(0, helper.Starts);
        Assert.False(limited.Elevation.CanRestartElevated);
        Assert.False(limited.Elevation.TryRestartElevated());
    }

    [Fact]
    public void LimitedBackend_PassesEveryProbeThrough()
    {
        var inner = new FakeBackend();
        var limited = new LimitedPlatformBackend(inner);

        Assert.Same(inner.Battery, limited.Battery);
        Assert.Same(inner.Smart, limited.Smart);
        Assert.Same(inner.Disks, limited.Disks);
        Assert.Same(inner.Cleanup, limited.Cleanup);
        Assert.Same(inner.BenchmarkIo, limited.BenchmarkIo);
        Assert.Equal(inner.OsName, limited.OsName);
        Assert.Equal(inner.Elevation.IsElevated, limited.Elevation.IsElevated);
    }
}
