using System.IO;

namespace DesktopOverlay.Native;

internal static class OverlayDataLoader
{
    private const int SlotCount = 24;
    private static readonly string ShortcutRoot = @"C:\快捷方式";
    private static readonly string ShortcutIconOverrideRoot = @"C:\Pictures\icon";
    private static readonly string CategoryIconRoot = @"C:\Pictures\icon\代表性图标";
    private static readonly string ShortcutIconRoot = Path.Combine(
        AppContext.BaseDirectory,
        "assets",
        "shortcut-icons");
    private static readonly string[] SupportedShortcutIconExtensions =
    [
        ".png",
        ".ico",
        ".jpg",
        ".jpeg",
        ".bmp"
    ];
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop-overlay-lite",
        "desktop-overlay-native",
        "interactive-wallpaper",
        ".git",
        ".agents",
        ".codex"
    };

    private static readonly string[] PreferredOrder =
    [
        "AIchat",
        "AIharness",
        "GalGame",
        "动漫",
        "商店",
        "娱乐",
        "学习",
        "小组件",
        "工作",
        "数学软件",
        "文本",
        "沙盒与基建",
        "游戏",
        "生产",
        "系统级",
        "网络",
        "通讯",
    ];

    public static IReadOnlyList<OverlaySection> LoadSections()
    {
        var configuration = OverlayConfigurationStore.Load();
        var sectionDirs = GetSectionDirectories();
        var sections = new List<OverlaySection>(SlotCount);

        for (var slotIndex = 0; slotIndex < SlotCount; slotIndex++)
        {
            if (slotIndex >= sectionDirs.Count)
            {
                sections.Add(new OverlaySection
                {
                    Id = slotIndex + 1,
                    Name = $"待配置 {slotIndex + 1}",
                    Populated = false,
                    Items = []
                });
                continue;
            }

            var sectionDir = sectionDirs[slotIndex];
            configuration.Sections.TryGetValue(sectionDir.Name, out var sectionConfiguration);
            sections.Add(new OverlaySection
            {
                Id = slotIndex + 1,
                Name = sectionDir.Name,
                Populated = true,
                CategoryIconPath = ResolveCategoryIconPath(sectionDir.Name, sectionConfiguration),
                Items = BuildItems(sectionDir, sectionConfiguration)
            });
        }

        return sections;
    }

    public static IReadOnlyList<string> GetWatchDirectories()
    {
        var watchDirectories = new List<string> { ShortcutRoot };
        watchDirectories.AddRange(GetSectionDirectories().Select(dir => dir.FullName));

        if (Directory.Exists(CategoryIconRoot))
        {
            watchDirectories.Add(CategoryIconRoot);
        }

        if (Directory.Exists(ShortcutIconOverrideRoot))
        {
            watchDirectories.Add(ShortcutIconOverrideRoot);
        }

        if (Directory.Exists(ShortcutIconRoot))
        {
            watchDirectories.Add(ShortcutIconRoot);
            foreach (var directory in Directory.GetDirectories(ShortcutIconRoot))
            {
                watchDirectories.Add(directory);
            }
        }

        var configDirectory = Path.GetDirectoryName(OverlayConfigurationStore.ConfigFilePath);
        if (!string.IsNullOrWhiteSpace(configDirectory) && Directory.Exists(configDirectory))
        {
            watchDirectories.Add(configDirectory);
        }

        return watchDirectories;
    }

    private static List<DirectoryInfo> GetSectionDirectories()
    {
        if (!Directory.Exists(ShortcutRoot))
        {
            return [];
        }

        var root = new DirectoryInfo(ShortcutRoot);
        var order = PreferredOrder
            .Select((name, index) => new { name, index })
            .ToDictionary(x => x.name, x => x.index, StringComparer.OrdinalIgnoreCase);

        return root.GetDirectories()
            .Where(dir => !dir.Name.StartsWith(".", StringComparison.Ordinal) && !IgnoredDirectories.Contains(dir.Name))
            .OrderBy(dir => order.TryGetValue(dir.Name, out var index) ? index : int.MaxValue)
            .ThenBy(dir => dir.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<OverlayShortcut> BuildItems(DirectoryInfo sectionDir, OverlaySectionConfiguration? sectionConfiguration)
    {
        var shortcutIconDirectory = Path.Combine(ShortcutIconRoot, sectionDir.Name);
        var items = new List<OverlayShortcut>();

        foreach (var file in sectionDir.GetFiles().OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase))
        {
            var extension = file.Extension.ToLowerInvariant();
            if (extension is not ".lnk" and not ".url")
            {
                continue;
            }

            if (file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            OverlayShortcutConfiguration? shortcutConfiguration = null;
            sectionConfiguration?.Shortcuts.TryGetValue(file.Name, out shortcutConfiguration);
            items.Add(new OverlayShortcut
            {
                Name = Path.GetFileNameWithoutExtension(file.Name),
                FileName = file.Name,
                Path = file.FullName,
                IconPath = ResolveShortcutIconPath(shortcutIconDirectory, file.Name, shortcutConfiguration),
                Subtitle = string.IsNullOrWhiteSpace(shortcutConfiguration?.Subtitle)
                    ? file.Name
                    : shortcutConfiguration!.Subtitle!
            });
        }

        return items;
    }

    private static string? ResolveCategoryIconPath(string sectionName, OverlaySectionConfiguration? sectionConfiguration)
    {
        if (!string.IsNullOrWhiteSpace(sectionConfiguration?.IconPath) && File.Exists(sectionConfiguration.IconPath))
        {
            return sectionConfiguration.IconPath;
        }

        if (!Directory.Exists(CategoryIconRoot))
        {
            return null;
        }

        var icoPath = Path.Combine(CategoryIconRoot, $"{sectionName}.ico");
        if (File.Exists(icoPath))
        {
            return icoPath;
        }

        var pngPath = Path.Combine(CategoryIconRoot, $"{sectionName}.png");
        return File.Exists(pngPath) ? pngPath : null;
    }

    private static string? ResolveShortcutIconPath(
        string shortcutIconDirectory,
        string shortcutFileName,
        OverlayShortcutConfiguration? shortcutConfiguration)
    {
        var stem = Path.GetFileNameWithoutExtension(shortcutFileName);

        if (!string.IsNullOrWhiteSpace(shortcutConfiguration?.IconPath) && File.Exists(shortcutConfiguration.IconPath))
        {
            return shortcutConfiguration.IconPath;
        }

        if (Directory.Exists(ShortcutIconOverrideRoot))
        {
            foreach (var extension in SupportedShortcutIconExtensions)
            {
                var overridePath = Path.Combine(ShortcutIconOverrideRoot, $"{stem}{extension}");
                if (File.Exists(overridePath))
                {
                    return overridePath;
                }
            }
        }

        var pngPath = Path.Combine(shortcutIconDirectory, $"{stem}.png");
        return File.Exists(pngPath) ? pngPath : null;
    }
}
