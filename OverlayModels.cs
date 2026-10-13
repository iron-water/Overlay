namespace DesktopOverlay.Native;

using Microsoft.UI.Xaml.Media;

public sealed class OverlaySection
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public bool Populated { get; set; }

    public string? CategoryIconPath { get; set; }

    public List<OverlayShortcut> Items { get; set; } = [];
}

public sealed class OverlayShortcut
{
    public string Name { get; set; } = string.Empty;

    public string FileName { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public string? IconPath { get; set; }

    public string Subtitle { get; set; } = string.Empty;

    public ImageSource? IconImage { get; set; }
}
