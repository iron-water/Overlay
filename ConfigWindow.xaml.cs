using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace DesktopOverlay.Native;

public sealed partial class ConfigWindow : Window
{
    private readonly ObservableCollection<EditableSection> _sections = [];
    private readonly Dictionary<string, ImageSource> _imageCache = new(StringComparer.OrdinalIgnoreCase);
    private OverlayConfiguration _configuration = new();
    private EditableSection? _selectedSection;

    public ConfigWindow()
    {
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var hwnd = WindowNative.GetWindowHandle(this);
        var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(id);
        appWindow.Resize(new Windows.Graphics.SizeInt32(1220, 820));
        appWindow.Move(new Windows.Graphics.PointInt32(120, 80));

        LoadData();
        RefreshStartupUi();
    }

    private void LoadData()
    {
        _configuration = OverlayConfigurationStore.Load();
        _sections.Clear();

        foreach (var section in OverlayDataLoader.LoadSections())
        {
            _configuration.Sections.TryGetValue(section.Name, out var sectionConfiguration);
            var editable = new EditableSection
            {
                Name = section.Name,
                CurrentIconPath = section.CategoryIconPath,
                CustomIconPath = sectionConfiguration?.IconPath
            };

            foreach (var shortcut in section.Items)
            {
                OverlayShortcutConfiguration? shortcutConfiguration = null;
                sectionConfiguration?.Shortcuts.TryGetValue(shortcut.FileName, out shortcutConfiguration);
                editable.Shortcuts.Add(new EditableShortcut
                {
                    Name = shortcut.Name,
                    FileName = shortcut.FileName,
                    ShortcutPath = shortcut.Path,
                    Subtitle = shortcut.Subtitle,
                    IconPath = shortcutConfiguration?.IconPath,
                    CurrentIconPath = shortcut.IconPath,
                    IconPreview = LoadImage(shortcut.IconPath ?? shortcutConfiguration?.IconPath, 48)
                });
            }

            _sections.Add(editable);
        }

        SectionsListBox.ItemsSource = _sections;
        if (_sections.Count > 0)
        {
            SectionsListBox.SelectedIndex = 0;
        }
        else
        {
            ApplySelection(null);
        }
    }

    private void ApplySelection(EditableSection? section)
    {
        _selectedSection = section;
        if (section is null)
        {
            SectionTitleText.Text = "请选择左侧大类";
            SectionSummaryText.Text = string.Empty;
            SectionIconPathText.Text = string.Empty;
            SectionIconPreview.Source = null;
            ShortcutsList.ItemsSource = null;
            return;
        }

        SectionTitleText.Text = section.Name;
        SectionSummaryText.Text = $"{section.Shortcuts.Count} 个快捷方式";
        SectionIconPathText.Text = section.CustomIconPath ?? section.CurrentIconPath ?? "未设置";
        SectionIconPreview.Source = LoadImage(section.CustomIconPath ?? section.CurrentIconPath, 72);
        ShortcutsList.ItemsSource = section.Shortcuts;
    }

    private void SaveConfiguration()
    {
        var configuration = new OverlayConfiguration();

        foreach (var section in _sections)
        {
            var sectionConfiguration = new OverlaySectionConfiguration
            {
                IconPath = NormalizeOptionalPath(section.CustomIconPath)
            };

            foreach (var shortcut in section.Shortcuts)
            {
                sectionConfiguration.Shortcuts[shortcut.FileName] = new OverlayShortcutConfiguration
                {
                    IconPath = NormalizeOptionalPath(shortcut.IconPath),
                    Subtitle = string.IsNullOrWhiteSpace(shortcut.Subtitle) ? shortcut.FileName : shortcut.Subtitle.Trim()
                };
            }

            configuration.Sections[section.Name] = sectionConfiguration;
        }

        OverlayConfigurationStore.Save(configuration);
        _configuration = configuration;
    }

    private static string? NormalizeOptionalPath(string? path)
    {
        return string.IsNullOrWhiteSpace(path) ? null : path.Trim();
    }

    private async Task<string?> PickIconFileAsync()
    {
        var picker = new FileOpenPicker();
        var hwnd = WindowNative.GetWindowHandle(this);
        InitializeWithWindow.Initialize(picker, hwnd);
        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".ico");
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");
        picker.FileTypeFilter.Add(".bmp");

        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    private ImageSource? LoadImage(string? path, int size)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        var key = $"{path}|{size}";
        if (_imageCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        try
        {
            var image = new BitmapImage(new Uri(path));
            _imageCache[key] = image;
            return image;
        }
        catch
        {
            return null;
        }
    }

    private void SectionsListBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ApplySelection(SectionsListBox.SelectedItem as EditableSection);
    }

    private void ReloadButton_OnClick(object sender, RoutedEventArgs e)
    {
        _imageCache.Clear();
        LoadData();
        RefreshStartupUi();
    }

    private void RefreshStartupUi()
    {
        var isEnabled = StartupRegistration.IsEnabled();
        StartupStatusText.Text = isEnabled ? "状态：已开启" : "状态：未开启";
        ToggleStartupButton.Content = isEnabled ? "关闭自启" : "开启自启";
    }

    private async void ToggleStartupButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (StartupRegistration.IsEnabled())
            {
                StartupRegistration.Disable();
            }
            else
            {
                StartupRegistration.Enable();
            }

            RefreshStartupUi();
        }
        catch (Exception ex)
        {
            await ShowDialogAsync("操作失败", $"切换开机自启失败：{ex.Message}");
        }
    }

    private void LaunchOverlayButton_OnClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            {
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true
            });
        }
        catch
        {
            // ignore
        }
    }

    private async void SaveButton_OnClick(object sender, RoutedEventArgs e)
    {
        SaveConfiguration();
        await ShowDialogAsync("保存成功", "配置已保存，桌面层会自动热更新。");
    }

    private async void PickSectionIconButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedSection is null)
        {
            return;
        }

        var file = await PickIconFileAsync();
        if (file is null)
        {
            return;
        }

        _selectedSection.CustomIconPath = file;
        SectionIconPathText.Text = file;
        SectionIconPreview.Source = LoadImage(file, 72);
    }

    private void ResetSectionIconButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedSection is null)
        {
            return;
        }

        _selectedSection.CustomIconPath = null;
        SectionIconPathText.Text = _selectedSection.CurrentIconPath ?? "未设置";
        SectionIconPreview.Source = LoadImage(_selectedSection.CurrentIconPath, 72);
    }

    private async void PickShortcutIconButton_OnClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not EditableShortcut shortcut)
        {
            return;
        }

        var file = await PickIconFileAsync();
        if (file is null)
        {
            return;
        }

        shortcut.IconPath = file;
        shortcut.IconPreview = LoadImage(file, 48);
    }

    private void ResetShortcutIconButton_OnClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not EditableShortcut shortcut)
        {
            return;
        }

        shortcut.IconPath = null;
        shortcut.IconPreview = LoadImage(shortcut.CurrentIconPath, 48);
    }

    private async Task ShowDialogAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "确定",
            XamlRoot = Content.XamlRoot
        };

        await dialog.ShowAsync();
    }
}

public sealed class EditableSection : INotifyPropertyChanged
{
    private string? _customIconPath;

    public string Name { get; set; } = string.Empty;

    public string? CurrentIconPath { get; set; }

    public string? CustomIconPath
    {
        get => _customIconPath;
        set
        {
            _customIconPath = value;
            OnPropertyChanged();
        }
    }

    public ObservableCollection<EditableShortcut> Shortcuts { get; } = [];

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class EditableShortcut : INotifyPropertyChanged
{
    private string _subtitle = string.Empty;
    private string? _iconPath;
    private ImageSource? _iconPreview;

    public string Name { get; set; } = string.Empty;

    public string FileName { get; set; } = string.Empty;

    public string ShortcutPath { get; set; } = string.Empty;

    public string? CurrentIconPath { get; set; }

    public string Subtitle
    {
        get => _subtitle;
        set
        {
            _subtitle = value;
            OnPropertyChanged();
        }
    }

    public string? IconPath
    {
        get => _iconPath;
        set
        {
            _iconPath = value;
            OnPropertyChanged();
        }
    }

    public ImageSource? IconPreview
    {
        get => _iconPreview;
        set
        {
            _iconPreview = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
