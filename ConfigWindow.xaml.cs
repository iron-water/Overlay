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

    // ==================== 添加软件 ====================

    private readonly ObservableCollection<InstalledAppItem> _installedApps = [];
    private readonly List<InstalledAppItem> _allInstalledApps = [];
    private InstalledAppItem? _selectedApp;
    private string? _customIconSourcePath;
    private bool _appsLoaded;

    private void ShowEditorButton_OnClick(object sender, RoutedEventArgs e)
    {
        EditorPanel.Visibility = Visibility.Visible;
        AddAppsPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowAddAppsButton_OnClick(object sender, RoutedEventArgs e)
    {
        EditorPanel.Visibility = Visibility.Collapsed;
        AddAppsPanel.Visibility = Visibility.Visible;
        if (!_appsLoaded)
        {
            _appsLoaded = true;
            _ = LoadInstalledAppsAsync();
        }
    }

    private async Task LoadInstalledAppsAsync()
    {
        AddAppStatusText.Text = "正在扫描本机已安装的软件…";
        InstalledAppsList.IsEnabled = false;

        var scanned = await Task.Run(() => InstalledAppsScanner.Scan());

        _allInstalledApps.Clear();
        _installedApps.Clear();
        foreach (var app in scanned)
        {
            var item = new InstalledAppItem
            {
                Name = app.Name,
                ExePath = app.ExePath,
                SourceShortcutPath = app.SourceShortcutPath,
            };
            _allInstalledApps.Add(item);
            _installedApps.Add(item);
        }

        InstalledAppsList.ItemsSource = _installedApps;
        InstalledAppsList.IsEnabled = true;

        // Fill the section picker with the real section names.
        TargetSectionCombo.ItemsSource = OverlayDataLoader.LoadSections()
            .Where(s => s.Populated)
            .Select(s => s.Name)
            .ToList();

        AddAppStatusText.Text = $"扫描到 {_allInstalledApps.Count} 个软件，正在后台提取图标…";

        // Extract icons lazily in the background so the list shows immediately.
        _ = Task.Run(async () =>
        {
            foreach (var item in _allInstalledApps)
            {
                var icon = await IconService.GetHighResIconAsync(item.ExePath, 96);
                if (icon is not null)
                {
                    var path = SaveBitmapTemp(item, icon);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        item.ExtractedIconPath = path;
                        item.IconPreview = LoadImage(path, 40);
                    });
                }
            }

            DispatcherQueue.TryEnqueue(() =>
                AddAppStatusText.Text = $"已就绪：{_allInstalledApps.Count} 个软件");
        });
    }

    private static string? SaveBitmapTemp(InstalledAppItem item, System.Drawing.Bitmap bitmap)
    {
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "winui3-overlay-icons");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, SanitizeForFile(item.Name) + ".png");
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            bitmap.Dispose();
            return path;
        }
        catch
        {
            return null;
        }
    }

    private static string SanitizeForFile(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "icon" : cleaned;
    }

    private void AppSearchBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        var query = AppSearchBox.Text.Trim();
        _installedApps.Clear();
        foreach (var app in _allInstalledApps)
        {
            if (string.IsNullOrEmpty(query) ||
                app.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                app.ExePath.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                _installedApps.Add(app);
            }
        }
    }

    private async void InstalledAppsList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedApp = InstalledAppsList.SelectedItem as InstalledAppItem;
        if (_selectedApp is null)
        {
            return;
        }

        AddAppNameBox.Text = _selectedApp.Name;
        AutoExtractIconCheck.IsChecked = true;
        CustomIconCheck.IsChecked = false;
        _customIconSourcePath = null;
        CustomIconPathText.Text = "未选择图片";
        PickCustomIconButton.IsEnabled = false;

        // Show extracted icon preview now if already available; otherwise wait.
        if (!string.IsNullOrWhiteSpace(_selectedApp.ExtractedIconPath))
        {
            AddAppIconPreview.Source = LoadImage(_selectedApp.ExtractedIconPath, 64);
        }
        else
        {
            var icon = await IconService.GetHighResIconAsync(_selectedApp.ExePath, 96);
            if (icon is not null)
            {
                var path = SaveBitmapTemp(_selectedApp, icon);
                _selectedApp.ExtractedIconPath = path;
                AddAppIconPreview.Source = LoadImage(path, 64);
            }
        }
    }

    private void IconOptionChanged(object sender, RoutedEventArgs e)
    {
        if (AutoExtractIconCheck is null || CustomIconCheck is null)
        {
            return;
        }

        // Keep them mutually exclusive.
        if (sender == AutoExtractIconCheck && AutoExtractIconCheck.IsChecked == true)
        {
            CustomIconCheck.IsChecked = false;
        }
        else if (sender == CustomIconCheck && CustomIconCheck.IsChecked == true)
        {
            AutoExtractIconCheck.IsChecked = false;
        }

        PickCustomIconButton.IsEnabled = CustomIconCheck.IsChecked == true;

        if (_selectedApp is not null && AutoExtractIconCheck.IsChecked == true)
        {
            AddAppIconPreview.Source = LoadImage(_selectedApp.ExtractedIconPath, 64);
        }
        else if (CustomIconCheck.IsChecked == true && _customIconSourcePath is not null)
        {
            AddAppIconPreview.Source = LoadImage(_customIconSourcePath, 64);
        }
    }

    private async void PickCustomIconButton_OnClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        var hwnd = WindowNative.GetWindowHandle(this);
        InitializeWithWindow.Initialize(picker, hwnd);

        // Accept every image format; conversion normalizes to png.
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff",
                                    ".webp", ".avif", ".heic", ".heif", ".ico" })
        {
            picker.FileTypeFilter.Add(ext);
        }

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        _customIconSourcePath = file.Path;
        CustomIconPathText.Text = file.Path;
        AddAppIconPreview.Source = LoadImage(file.Path, 64);
    }

    private async void AddAppButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedApp is null)
        {
            await ShowDialogAsync("未选择软件", "请先在左侧列表里选择一个软件。");
            return;
        }

        var sectionName = TargetSectionCombo.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(sectionName))
        {
            await ShowDialogAsync("未选择分区", "请选择要把这个软件放进哪个分区。");
            return;
        }

        var displayName = string.IsNullOrWhiteSpace(AddAppNameBox.Text)
            ? _selectedApp.Name
            : AddAppNameBox.Text.Trim();

        var sectionDir = Path.Combine(@"C:\快捷方式", sectionName);
        var iconDir = Path.Combine(@"C:\Pictures\icon");

        // Resolve which icon file to persist.
        string? iconPath = null;
        if (CustomIconCheck.IsChecked == true && !string.IsNullOrWhiteSpace(_customIconSourcePath))
        {
            iconPath = await IconService.ConvertImageToPngAsync(
                _customIconSourcePath, iconDir, SanitizeForFile(displayName));
            if (iconPath is null)
            {
                await ShowDialogAsync("图标转换失败",
                    "这张图片格式本机无法解码（avif/heic/webp 需要系统已装对应解码器）。已改用自动提取图标。");
            }
        }

        if (iconPath is null && AutoExtractIconCheck.IsChecked == true)
        {
            iconPath = !string.IsNullOrWhiteSpace(_selectedApp.ExtractedIconPath)
                ? CopyIconInto(iconDir, _selectedApp.ExtractedIconPath, SanitizeForFile(displayName))
                : await IconService.SaveExtractedIconAsync(
                    _selectedApp.ExePath, iconDir, SanitizeForFile(displayName));
        }

        // Create the .lnk into the chosen section folder.
        var linkPath = ShortcutService.CreateShortcut(sectionDir, displayName, _selectedApp.ExePath);
        if (linkPath is null)
        {
            await ShowDialogAsync("添加失败", $"无法在 {sectionDir} 创建快捷方式。");
            return;
        }

        // Persist the icon choice into overlay-config.json so it wins over auto-scan.
        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            var config = OverlayConfigurationStore.Load();
            if (!config.Sections.TryGetValue(sectionName, out var sectionConfig))
            {
                sectionConfig = new OverlaySectionConfiguration();
                config.Sections[sectionName] = sectionConfig;
            }
            var fileName = Path.GetFileName(linkPath);
            if (!sectionConfig.Shortcuts.TryGetValue(fileName, out var shortcutConfig))
            {
                shortcutConfig = new OverlayShortcutConfiguration();
                sectionConfig.Shortcuts[fileName] = shortcutConfig;
            }
            shortcutConfig.IconPath = iconPath;
            OverlayConfigurationStore.Save(config);
        }

        AddAppStatusText.Text = $"已添加「{displayName}」到分区「{sectionName}」。";
        await ShowDialogAsync("添加成功",
            $"「{displayName}」已加入分区「{sectionName}」。\n桌面层会自动热更新显示。");
    }

    private static string? CopyIconInto(string iconDir, string sourcePath, string stem)
    {
        try
        {
            Directory.CreateDirectory(iconDir);
            var dest = Path.Combine(iconDir, stem + ".png");
            File.Copy(sourcePath, dest, overwrite: true);
            return dest;
        }
        catch
        {
            return null;
        }
    }

    private sealed class InstalledAppItem : INotifyPropertyChanged
    {
        private ImageSource? _iconPreview;

        public string Name { get; set; } = string.Empty;
        public string ExePath { get; set; } = string.Empty;
        public string SourceShortcutPath { get; set; } = string.Empty;
        public string? ExtractedIconPath { get; set; }

        public ImageSource? IconPreview
        {
            get => _iconPreview;
            set
            {
                _iconPreview = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconPreview)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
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
