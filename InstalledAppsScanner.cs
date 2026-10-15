using System.IO;
using Microsoft.Win32;

namespace DesktopOverlay.Native;

/// <summary>
/// Discovers installed applications on this machine so the user can pick which ones
/// to surface in the overlay. Sources, in priority order:
///   1. Start Menu shortcuts (per-user + all-users) — resolved to their target exe.
///   2. Registry Uninstall entries that have a DisplayIcon / InstallLocation exe.
/// </summary>
internal static class InstalledAppsScanner
{
    public sealed record InstalledApp(string Name, string ExePath, string SourceShortcutPath);

    public static List<InstalledApp> Scan()
    {
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in ScanStartMenu())
        {
            apps.TryAdd(NormalizeKey(app.ExePath), app);
        }

        foreach (var app in ScanRegistry())
        {
            apps.TryAdd(NormalizeKey(app.ExePath), app);
        }

        return apps.Values
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string NormalizeKey(string path) =>
        Path.GetFullPath(path).Trim().ToLowerInvariant();

    private static IEnumerable<InstalledApp> ScanStartMenu()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        };

        // Resolve via WScript.Shell (late-bound so no COM reference assembly is needed).
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        dynamic? shell = shellType is null ? null : Activator.CreateInstance(shellType);

        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            IEnumerable<string> links;
            try
            {
                links = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories).ToList();
            }
            catch
            {
                continue;
            }

            foreach (var linkPath in links)
            {
                string? target = null;
                try
                {
                    if (shell is not null)
                    {
                        dynamic shortcut = shell.CreateShortcut(linkPath);
                        target = shortcut.TargetPath;
                    }
                }
                catch
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(target) || !File.Exists(target))
                {
                    continue;
                }

                if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var name = Path.GetFileNameWithoutExtension(linkPath);
                yield return new InstalledApp(name, target, linkPath);
            }
        }
    }

    private static IEnumerable<InstalledApp> ScanRegistry()
    {
        var uninstallRoots = new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
        };

        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var root in uninstallRoots)
            {
                RegistryKey? key = null;
                try
                {
                    key = hive.OpenSubKey(root, writable: false);
                }
                catch
                {
                    // Access denied on a hive path — skip it entirely.
                }

                if (key is null)
                {
                    continue;
                }

                string[] subNames;
                try
                {
                    subNames = key.GetSubKeyNames();
                }
                catch
                {
                    continue;
                }

                foreach (var subName in subNames)
                {
                    RegistryKey? sub = null;
                    try
                    {
                        sub = key.OpenSubKey(subName, writable: false);
                    }
                    catch
                    {
                        // A single locked/protected uninstall entry must not abort the whole scan.
                    }

                    if (sub is null)
                    {
                        continue;
                    }

                    using (sub)
                    {
                    var displayName = sub.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(displayName))
                    {
                        continue;
                    }

                    if (sub.GetValue("SystemComponent") is int sc && sc == 1)
                    {
                        continue;
                    }

                    var exe = ResolveUninstallExe(sub);
                    if (exe is null)
                    {
                        continue;
                    }

                    yield return new InstalledApp(displayName.Trim(), exe, string.Empty);
                    }
                }
            }
        }
    }

    private static string? ResolveUninstallExe(RegistryKey sub)
    {
        var icon = sub.GetValue("DisplayIcon") as string;
        if (!string.IsNullOrWhiteSpace(icon))
        {
            var cleaned = icon.Trim().Trim('"');
            var comma = cleaned.LastIndexOf(',');
            if (comma > 0)
            {
                cleaned = cleaned[..comma].Trim().Trim('"');
            }

            if (cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(cleaned))
            {
                return cleaned;
            }
        }

        var installLocation = sub.GetValue("InstallLocation") as string;
        if (!string.IsNullOrWhiteSpace(installLocation) && Directory.Exists(installLocation))
        {
            try
            {
                var name = (sub.GetValue("DisplayName") as string ?? string.Empty).Trim();
                var exes = Directory.EnumerateFiles(installLocation, "*.exe")
                    .OrderBy(f => f.Length)
                    .ToList();
                var preferred = exes.FirstOrDefault(f =>
                    !string.IsNullOrEmpty(name) &&
                    Path.GetFileNameWithoutExtension(f).IndexOf(
                        name.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) >= 0);
                return preferred ?? exes.FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        return null;
    }
}
