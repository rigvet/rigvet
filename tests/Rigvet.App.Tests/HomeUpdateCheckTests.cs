using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Rigvet.App.Services;
using Rigvet.App.ViewModels;
using Rigvet.App.Views;
using Rigvet.Core.Updates;
using Xunit;

namespace Rigvet.App.Tests;

/// <summary>The Home page's version/update card. Nothing here touches the network or starts a process.</summary>
public sealed class HomeUpdateCheckTests
{
    private static readonly ReleaseVersion Newer = new(99, 0, 0);

    private static readonly UpdatePackage Package = new(
        "rigvet-99.0.0-win-x64-setup.exe",
        new Uri("https://github.com/rigvet/rigvet/releases/download/v99.0.0/rigvet-99.0.0-win-x64-setup.exe"),
        12 * 1024 * 1024,
        new Uri("https://github.com/rigvet/rigvet/releases/download/v99.0.0/SHA256SUMS"));

    private static UpdateCheckResult Available(ReleaseVersion current) => new(
        UpdateCheckStatus.UpdateAvailable,
        current,
        new LatestRelease(Newer, "v99.0.0", new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero),
            new Uri("https://github.com/rigvet/rigvet/releases/tag/v99.0.0"), Package));

    private sealed class FakeClient(Func<ReleaseVersion, UpdateCheckResult> check, Func<string>? download = null) : IUpdateClient
    {
        public int Checks { get; private set; }
        public int Downloads { get; private set; }
        public bool Disposed { get; private set; }

        public Task<UpdateCheckResult> CheckAsync(ReleaseVersion current, CancellationToken cancellationToken)
        {
            Checks++;
            return Task.FromResult(check(current));
        }

        public Task<string> DownloadInstallerAsync(UpdatePackage package, string tempRoot, IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken)
        {
            Downloads++;
            progress?.Report(new UpdateDownloadProgress(package.Size, package.Size));
            return Task.FromResult(download?.Invoke() ?? Path.Combine(tempRoot, "rigvet-update-test", package.FileName));
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeInstaller : IInstallerHost
    {
        public List<(string Path, string Language)> Started { get; } = [];
        public int Shutdowns { get; private set; }

        public bool StartInstaller(string installerPath, string language)
        {
            Started.Add((installerPath, language));
            return true;
        }

        public void ShutdownApp() => Shutdowns++;
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }

    private static void Pump()
    {
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static (Window Window, HomeView View, HomeViewModel Vm, MainViewModel Main) Open(UpdateEnvironment env)
    {
        var services = TestAppBuilder.Services;
        services.SetLanguage("en");
        var main = new MainViewModel(services);
        var vm = new HomeViewModel(services, main.NavGroups, _ => { }, env);
        var view = new HomeView { DataContext = vm };
        var window = new Window { Content = view, Width = 1000, Height = 900 };
        window.Show();
        vm.SetActive(true);
        Pump();
        return (window, view, vm, main);
    }

    private static void Close(Window window, HomeViewModel vm, MainViewModel main)
    {
        window.Close();
        vm.Dispose();
        main.Dispose();
    }

    private static T Named<T>(HomeView view, string name) where T : Control =>
        view.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Click(HomeView view, string name)
    {
        var button = Named<Button>(view, name);
        Assert.True(button.IsEffectivelyVisible, name + " should be visible");
        Assert.True(button.Command!.CanExecute(null), name + " should be enabled");
        button.Command.Execute(null);
        Pump();
    }

    [Fact]
    public void Card_shows_version_and_opening_the_page_sends_nothing()
    {
        Ui.Run(() =>
        {
            var handler = new CountingHandler();
            var created = 0;
            var env = new UpdateEnvironment(false, () =>
            {
                created++;
                return new GitHubUpdateClient(handler, "0.0.0");
            }, new FakeInstaller(), Path.GetTempPath());
            var (window, view, vm, main) = Open(env);
            try
            {
                var version = Named<TextBlock>(view, "UpdateVersion");
                Assert.Equal($"Version {AppServices.AppVersion}, portable", version.Text);
                Assert.True(Named<Button>(view, "CheckUpdatesButton").IsEffectivelyVisible);
                Assert.False(Named<TextBlock>(view, "UpdateMessage").IsEffectivelyVisible);

                // Re-activating (window restored, page revisited) still sends nothing.
                vm.SetActive(false);
                vm.SetActive(true);
                Pump();
                Assert.Equal(0, created);
                Assert.Equal(0, handler.Calls);
            }
            finally
            {
                Close(window, vm, main);
            }

            Assert.Equal(0, handler.Calls);
        });
    }

    [Fact]
    public void Installed_build_check_shows_available_then_updates_after_second_click()
    {
        Ui.Run(() =>
        {
            var clients = new List<FakeClient>();
            var installer = new FakeInstaller();
            var env = new UpdateEnvironment(true, () =>
            {
                var c = new FakeClient(Available);
                clients.Add(c);
                return c;
            }, installer, Path.GetTempPath());
            var (window, view, vm, main) = Open(env);
            try
            {
                Assert.Contains("installed", Named<TextBlock>(view, "UpdateVersion").Text, StringComparison.Ordinal);
                Click(view, "CheckUpdatesButton");

                var message = Named<TextBlock>(view, "UpdateMessage");
                Assert.True(message.IsEffectivelyVisible);
                Assert.StartsWith("Version 99.0.0 is available (published ", message.Text, StringComparison.Ordinal);
                var notes = Named<HyperlinkButton>(view, "ReleaseNotesLink");
                Assert.True(notes.IsEffectivelyVisible);
                Assert.Equal(new Uri("https://github.com/rigvet/rigvet/releases/tag/v99.0.0"), notes.NavigateUri);
                Assert.False(Named<HyperlinkButton>(view, "UpdateWebsiteLink").IsEffectivelyVisible);
                Assert.Single(clients);
                Assert.True(clients[0].Disposed);

                // First click only explains; nothing is downloaded.
                Click(view, "OfferUpdateButton");
                Assert.True(Named<Button>(view, "UpdateNowButton").IsEffectivelyVisible);
                Assert.Contains("99.0.0", vm.Update.ConfirmText, StringComparison.Ordinal);
                Assert.Contains(Rigvet.App.Localization.Fmt.Bytes(Package.Size), vm.Update.ConfirmText, StringComparison.Ordinal);
                Assert.Contains("Rigvet will close", vm.Update.ConfirmText, StringComparison.Ordinal);
                Assert.Equal(0, clients[0].Downloads);
                Assert.Empty(installer.Started);

                // "Not now" backs out.
                Click(view, "NotNowButton");
                Assert.False(Named<Button>(view, "UpdateNowButton").IsEffectivelyVisible);

                Click(view, "OfferUpdateButton");
                Click(view, "UpdateNowButton");
                Assert.Equal(2, clients.Count);
                Assert.Equal(1, clients[1].Downloads);
                var (path, language) = Assert.Single(installer.Started);
                Assert.EndsWith("rigvet-99.0.0-win-x64-setup.exe", path, StringComparison.Ordinal);
                Assert.Equal("en", language);
                Assert.Equal(1, installer.Shutdowns);
            }
            finally
            {
                Close(window, vm, main);
            }
        });
    }

    [Fact]
    public void Portable_build_reports_latest_and_links_to_website_without_update_button()
    {
        Ui.Run(() =>
        {
            var env = new UpdateEnvironment(false, () => new FakeClient(Available), new FakeInstaller(), Path.GetTempPath());
            var (window, view, vm, main) = Open(env);
            try
            {
                Click(view, "CheckUpdatesButton");
                Assert.Equal(
                    $"Latest release is v99.0.0, newer than yours ({AppServices.AppVersion}). Get it from the website.",
                    Named<TextBlock>(view, "UpdateMessage").Text);
                var site = Named<HyperlinkButton>(view, "UpdateWebsiteLink");
                Assert.True(site.IsEffectivelyVisible);
                Assert.Equal(new Uri("https://rigvet.github.io/"), site.NavigateUri);
                Assert.False(Named<Button>(view, "OfferUpdateButton").IsEffectivelyVisible);
                Assert.False(Named<HyperlinkButton>(view, "ReleaseNotesLink").IsEffectivelyVisible);
            }
            finally
            {
                Close(window, vm, main);
            }
        });
    }

    [Fact]
    public void Verification_failure_shows_error_and_runs_nothing()
    {
        Ui.Run(() =>
        {
            var installer = new FakeInstaller();
            var env = new UpdateEnvironment(true, () => new FakeClient(
                Available,
                () => throw new UpdateException(UpdateDownloadError.ChecksumMismatch, "SHA-256 mismatch.")), installer, Path.GetTempPath());
            var (window, view, vm, main) = Open(env);
            try
            {
                Click(view, "CheckUpdatesButton");
                Click(view, "OfferUpdateButton");
                Click(view, "UpdateNowButton");
                var message = Named<TextBlock>(view, "UpdateMessage");
                Assert.Contains("doesn't match SHA256SUMS", message.Text, StringComparison.Ordinal);
                Assert.True(vm.Update.MessageIsError);
                Assert.Empty(installer.Started);
                Assert.Equal(0, installer.Shutdowns);
                Assert.True(Named<Button>(view, "CheckUpdatesButton").Command!.CanExecute(null));
            }
            finally
            {
                Close(window, vm, main);
            }
        });
    }

    [Theory]
    [InlineData(UpdateCheckStatus.RateLimited, "GitHub limits anonymous checks to 60 per hour; try again later.")]
    [InlineData(UpdateCheckStatus.Offline, "Couldn't reach GitHub. Check your internet connection.")]
    [InlineData(UpdateCheckStatus.Timeout, "GitHub didn't answer in time. Try again later.")]
    [InlineData(UpdateCheckStatus.BadResponse, "GitHub sent an unexpected response.")]
    public void Check_errors_show_a_short_message(UpdateCheckStatus status, string expected)
    {
        Ui.Run(() =>
        {
            var env = new UpdateEnvironment(true, () => new FakeClient(c => new UpdateCheckResult(status, c)), new FakeInstaller(), Path.GetTempPath());
            var (window, view, vm, main) = Open(env);
            try
            {
                Click(view, "CheckUpdatesButton");
                Assert.Equal(expected, Named<TextBlock>(view, "UpdateMessage").Text);
                Assert.True(vm.Update.MessageIsError);
                Assert.False(Named<Button>(view, "OfferUpdateButton").IsEffectivelyVisible);
            }
            finally
            {
                Close(window, vm, main);
            }
        });
    }

    [Fact]
    public void Dev_build_newer_than_latest_and_language_switch()
    {
        Ui.Run(() =>
        {
            var env = new UpdateEnvironment(true, () => new FakeClient(c => new UpdateCheckResult(
                UpdateCheckStatus.NewerThanLatest, c,
                new LatestRelease(new ReleaseVersion(0, 0, 1), "v0.0.1", null, new Uri("https://github.com/rigvet/rigvet/releases/tag/v0.0.1"), null))),
                new FakeInstaller(), Path.GetTempPath());
            var (window, view, vm, main) = Open(env);
            try
            {
                Click(view, "CheckUpdatesButton");
                Assert.Equal($"Your version ({AppServices.AppVersion}) is newer than the latest release (0.0.1).", Named<TextBlock>(view, "UpdateMessage").Text);
                TestAppBuilder.Services.SetLanguage("de");
                Pump();
                Assert.Equal($"Ihre Version ({AppServices.AppVersion}) ist neuer als die neueste Veröffentlichung (0.0.1).", Named<TextBlock>(view, "UpdateMessage").Text);
            }
            finally
            {
                TestAppBuilder.Services.SetLanguage("en");
                Close(window, vm, main);
            }
        });
    }
}
