using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Rigvet.App.Settings;
using Rigvet.Core.Updates;

namespace Rigvet.App.Services;

/// <summary>Starts the verified installer and closes Rigvet. Behind an interface so tests never launch processes.</summary>
public interface IInstallerHost
{
    /// <summary>Starts the installer; false (no exception) when Windows refused to start it.</summary>
    bool StartInstaller(string installerPath, string language);

    /// <summary>Closes the app through the Avalonia lifetime (windows are disposed as on a normal exit).</summary>
    void ShutdownApp();
}

/// <summary>Everything the update card needs from the outside world; tests pass fakes.</summary>
/// <param name="IsInstalled">True when the installer's <c>installed.txt</c> is next to the exe.</param>
/// <param name="CreateClient">Creates a GitHub client; called only when the user presses a button, disposed after.</param>
/// <param name="TempRoot">Where the <c>rigvet-update-&lt;guid&gt;</c> download folder is created.</param>
public sealed record UpdateEnvironment(bool IsInstalled, Func<IUpdateClient> CreateClient, IInstallerHost Installer, string TempRoot)
{
    public static UpdateEnvironment CreateDefault() =>
        new(
            File.Exists(Path.Combine(AppContext.BaseDirectory, SettingsStore.InstalledMarker)),
            () => GitHubUpdateClient.Create(AppServices.AppVersion),
            new ProcessInstallerHost(),
            Path.GetTempPath());
}

/// <summary>Real <see cref="IInstallerHost"/>: runs the Inno Setup installer silently and shuts the app down.</summary>
internal sealed class ProcessInstallerHost : IInstallerHost
{
    /// <summary>
    /// Inno Setup switches: progress window only (no wizard), no "This will install..." prompt, no message boxes, no
    /// reboot, close running copies. The per-user install upgrades in place via its fixed AppId, and the [Run] entry
    /// for silent per-user installs starts Rigvet again afterwards.
    /// </summary>
    internal const string Arguments = "/SILENT /SP- /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS";

    public bool StartInstaller(string installerPath, string language)
    {
        try
        {
            var lang = language is "en" or "de" or "ru" ? language : "en";
            using var process = Process.Start(new ProcessStartInfo(installerPath, $"{Arguments} /LANG={lang}")
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(installerPath)!,
            });
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    public void ShutdownApp()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }
}
