using System.IO;

namespace DesktopOverlay.Native;

/// <summary>
/// Creates .lnk files inside the overlay's category folders (C:\快捷方式\<分区>\)
/// so newly added software shows up in the overlay the same way existing shortcuts do.
/// Uses late-bound WScript.Shell — no COM reference assembly needed.
/// </summary>
internal static class ShortcutService
{
    public static string? CreateShortcut(
        string sectionDirectory,
        string displayName,
        string targetExePath,
        string? iconLocation = null)
    {
        if (string.IsNullOrWhiteSpace(sectionDirectory) ||
            string.IsNullOrWhiteSpace(targetExePath) ||
            !File.Exists(targetExePath))
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(sectionDirectory);
            var linkPath = Path.Combine(sectionDirectory, SanitizeFileName(displayName) + ".lnk");

            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                return null;
            }

            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(linkPath);
            shortcut.TargetPath = targetExePath;
            shortcut.WorkingDirectory = Path.GetDirectoryName(targetExePath) ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(iconLocation))
            {
                shortcut.IconLocation = iconLocation;
            }
            shortcut.Save();

            return File.Exists(linkPath) ? linkPath : null;
        }
        catch
        {
            return null;
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "shortcut" : cleaned;
    }
}
