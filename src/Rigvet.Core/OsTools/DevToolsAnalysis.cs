using Rigvet.Core.Models;

namespace Rigvet.Core.OsTools;

/// <summary>A tool the Developer tools page looks for: file names tried in each PATH folder, in order.</summary>
public sealed record DevToolSpec(string Id, string Name, IReadOnlyList<string> Files);

/// <summary>
/// Pure logic behind the Developer tools page: which tools to look for, PATH analysis, the hosts file, version strings and
/// the PowerShell execution policy. File system access comes in as delegates, so this stays free of OS calls.
/// </summary>
public static class DevToolsAnalysis
{
    /// <summary>PATH lengths above this break some older tools and installers (the classic 2047-character limit).</summary>
    public const int LegacyPathLimit = 2047;

    public static IReadOnlyList<DevToolSpec> Catalog { get; } =
    [
        new("git", "Git", ["git.exe"]),
        new("gh", "GitHub CLI", ["gh.exe"]),
        new("node", "Node.js", ["node.exe"]),
        new("npm", "npm", ["npm.cmd"]),
        new("python", "Python", ["python.exe", "python3.exe"]),
        new("py", "Python launcher", ["py.exe"]),
        new("dotnet", ".NET", ["dotnet.exe"]),
        new("java", "Java", ["java.exe"]),
        new("go", "Go", ["go.exe"]),
        new("rustc", "Rust", ["rustc.exe"]),
        new("cargo", "Cargo", ["cargo.exe"]),
        new("cmake", "CMake", ["cmake.exe"]),
        new("clang", "Clang", ["clang.exe"]),
        new("gcc", "GCC", ["gcc.exe"]),
        new("pwsh", "PowerShell 7", ["pwsh.exe"]),
        new("docker", "Docker", ["docker.exe"]),
        new("kubectl", "kubectl", ["kubectl.exe"]),
        new("az", "Azure CLI", ["az.cmd"]),
        new("code", "Visual Studio Code", ["code.cmd", "code.exe"]),
        new("wsl", "WSL", ["wsl.exe"]),
        new("winget", "winget", ["winget.exe"]),
        new("ssh", "OpenSSH", ["ssh.exe"]),
        new("curl", "curl", ["curl.exe"]),
    ];

    /// <summary>
    /// Splits the machine and user PATH (machine first, as Windows builds a new process's PATH) and flags missing,
    /// duplicate and relative entries. Empty entries (";;") are dropped.
    /// </summary>
    public static IReadOnlyList<PathEntry> AnalyzePath(string? machine, string? user, Func<string, string> expand, Func<string, bool> directoryExists)
    {
        ArgumentNullException.ThrowIfNull(expand);
        ArgumentNullException.ThrowIfNull(directoryExists);
        var result = new List<PathEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (raw, scope) in Split(machine, PathScope.Machine).Concat(Split(user, PathScope.User)))
        {
            var expanded = Clean(expand(raw));
            PathProblem problem;
            if (!IsAbsolute(expanded))
            {
                problem = PathProblem.Relative;
            }
            else if (!seen.Add(Key(expanded)))
            {
                problem = PathProblem.Duplicate;
            }
            else
            {
                problem = directoryExists(expanded) ? PathProblem.None : PathProblem.Missing;
            }

            result.Add(new PathEntry(raw, scope, problem));
        }

        return result;
    }

    /// <summary>The folders to search, in PATH order, expanded and without duplicates or broken entries.</summary>
    public static IReadOnlyList<string> SearchFolders(IEnumerable<PathEntry> entries, Func<string, string> expand) =>
        [.. entries.Where(e => e.Problem == PathProblem.None).Select(e => Clean(expand(e.Value)))];

    /// <summary>First match of <paramref name="spec"/> on the given folders, or null.</summary>
    public static string? Find(DevToolSpec spec, IReadOnlyList<string> folders, Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(spec);
        foreach (var folder in folders)
        {
            foreach (var file in spec.Files)
            {
                var path = folder.TrimEnd('\\', '/') + "\\" + file;
                if (fileExists(path))
                {
                    return path;
                }
            }
        }

        return null;
    }

    /// <summary>An app execution alias in <c>...\Microsoft\WindowsApps\</c> (winget, Store apps, the python.exe Store stub).</summary>
    public static bool IsAppAlias(string? path) =>
        path is not null && path.Contains(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    /// <summary>"2.47.1.windows.1" stays, "8.0.404+abc" becomes "8.0.404", "1.0.0.0 (built by ...)" becomes "1.0.0.0".</summary>
    public static string? CleanVersion(string? productVersion)
    {
        if (string.IsNullOrWhiteSpace(productVersion))
        {
            return null;
        }

        var v = productVersion.Trim();
        var cut = v.IndexOfAny([' ', '+', '(']);
        if (cut > 0)
        {
            v = v[..cut];
        }

        v = v.TrimEnd(',', '.');
        return v.Length == 0 || !char.IsAsciiDigit(v[0]) ? null : v;
    }

    /// <summary>Version folder names (sdk\8.0.404, shared\Microsoft.NETCore.App\9.0.0) sorted newest first; other names dropped.</summary>
    public static IReadOnlyList<string> SortVersions(IEnumerable<string> folderNames) =>
        [.. folderNames
            .Select(n => (Name: n, Version: ParseVersion(n)))
            .Where(x => x.Version is not null)
            .OrderByDescending(x => x.Version)
            .ThenByDescending(x => !x.Name.Contains('-', StringComparison.Ordinal)) // a release sorts above its previews
            .ThenByDescending(x => x.Name, StringComparer.Ordinal)
            .Select(x => x.Name)];

    /// <summary>Active lines of a hosts file: address plus one or more names, comments and blank lines skipped.</summary>
    public static IReadOnlyList<HostsEntry> ParseHosts(string? text)
    {
        var entries = new List<HostsEntry>();
        if (string.IsNullOrEmpty(text))
        {
            return entries;
        }

        foreach (var line in text.Split('\n'))
        {
            var hash = line.IndexOf('#', StringComparison.Ordinal);
            var content = (hash >= 0 ? line[..hash] : line).Trim();
            if (content.Length == 0)
            {
                continue;
            }

            var parts = content.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                entries.Add(new HostsEntry(parts[0], parts[1..]));
            }
        }

        return entries;
    }

    /// <summary>
    /// Effective Windows PowerShell execution policy: Group Policy (machine, then user), then CurrentUser, then LocalMachine,
    /// then the Windows default (Restricted on client Windows, RemoteSigned on Server). "Undefined" counts as not set.
    /// </summary>
    public static string EffectiveExecutionPolicy(string? machinePolicy, string? userPolicy, string? currentUser, string? localMachine, bool isServer)
    {
        foreach (var value in new[] { machinePolicy, userPolicy, currentUser, localMachine })
        {
            if (!string.IsNullOrWhiteSpace(value) && !value.Trim().Equals("Undefined", StringComparison.OrdinalIgnoreCase))
            {
                return value.Trim();
            }
        }

        return isServer ? "RemoteSigned" : "Restricted";
    }

    private static IEnumerable<(string Raw, PathScope Scope)> Split(string? value, PathScope scope) =>
        (value ?? string.Empty).Split(';').Select(s => s.Trim()).Where(s => s.Length > 0).Select(s => (s, scope));

    private static string Clean(string path) => path.Trim().Trim('"').Trim();

    private static string Key(string path) => path.TrimEnd('\\', '/');

    /// <summary>"C:\..." or a UNC path; checked by hand so the result doesn't depend on the OS the tests run on.</summary>
    private static bool IsAbsolute(string path) =>
        (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/')
        || path.StartsWith(@"\\", StringComparison.Ordinal);

    private static Version? ParseVersion(string name)
    {
        var dash = name.IndexOf('-', StringComparison.Ordinal);
        return Version.TryParse(dash > 0 ? name[..dash] : name, out var v) ? v : null;
    }
}
