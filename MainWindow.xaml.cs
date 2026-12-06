using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Net.Http;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using Microsoft.Win32;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Media.Imaging;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using System.Collections.Concurrent;

namespace CIE;

public partial class MainWindow : Window
{
    private readonly MinecraftVersionService _versionService = new();
    private readonly MinecraftInstaller _installer = new();
    private readonly InstanceCatalog _catalog = new();
    private readonly GameLaunchService _launchService = new();
    private List<MinecraftVersion> _versions = [];
    private List<InstanceProfile> _instances = [];
    private List<ModrinthProjectHit> _modrinthHits = [];
    private readonly ConcurrentDictionary<string, string> _modrinthIconCache = new(StringComparer.OrdinalIgnoreCase);
    private ModrinthVersionInfo? _selectedModrinthVersion;
    private List<string> _modrinthPrerequisiteNames = [];
    private bool _isInstalling;
    private bool _launcherUpdateCheckInProgress;
    private bool _loadingGameSettings;
    private readonly Random _sakuraRandom = new();
    internal static readonly string ProfileDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CIE", "profile");
    private string _offlineName = "Player";
    private bool _isBlueTheme;
    private bool _isVioletTheme;
    private string _installRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CIE", "instances");

    public MainWindow()
    {
        InitializeComponent();
        AppVersionText.Text = $"Version {LauncherUpdateService.CurrentVersion.ToString(3)}";
        HomePage.IsVisibleChanged += HomePage_IsVisibleChanged;
        LoadInstallRoot();
        LoadThemePreference();
        LoadOfflineProfile();
        Loaded += MainWindow_Loaded;
    }

    private void LoadInstallRoot()
    {
        var path = Path.Combine(ProfileDirectory, "install-root.txt");
        if (File.Exists(path))
        {
            var saved = File.ReadAllText(path).Trim();
            if (!string.IsNullOrWhiteSpace(saved) && Path.IsPathRooted(saved)) _installRoot = saved;
        }
        InstallRootTextBox.Text = _installRoot;
    }

    private void ChooseInstallRootButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择 CIE 游戏文件保存位置", Multiselect = false };
        if (Directory.Exists(_installRoot)) dialog.FolderName = _installRoot;
        if (dialog.ShowDialog(this) != true) return;
        _installRoot = Path.GetFullPath(dialog.FolderName);
        Directory.CreateDirectory(ProfileDirectory);
        File.WriteAllText(Path.Combine(ProfileDirectory, "install-root.txt"), _installRoot);
        InstallRootTextBox.Text = _installRoot;
        InstallStatusText.Text = $"新版本将安装到：{_installRoot}";
    }

    private void LoadThemePreference()
    {
        var preferencePath = Path.Combine(ProfileDirectory, "theme.txt");
        var saved = File.Exists(preferencePath) ? File.ReadAllText(preferencePath).Trim() : "mono";
        _isBlueTheme = saved.Equals("blue", StringComparison.OrdinalIgnoreCase);
        _isVioletTheme = saved.Equals("violet", StringComparison.OrdinalIgnoreCase);
        ApplyTheme();
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isVioletTheme) { _isVioletTheme = false; _isBlueTheme = false; }
        else _isBlueTheme = !_isBlueTheme;
        Directory.CreateDirectory(ProfileDirectory);
        File.WriteAllText(Path.Combine(ProfileDirectory, "theme.txt"), _isBlueTheme ? "blue" : "mono");
        ApplyTheme();
    }

    private void VioletThemeButton_Click(object sender, RoutedEventArgs e)
    {
        _isVioletTheme = !_isVioletTheme;
        _isBlueTheme = false;
        Directory.CreateDirectory(ProfileDirectory);
        File.WriteAllText(Path.Combine(ProfileDirectory, "theme.txt"), _isVioletTheme ? "violet" : "mono");
        ApplyTheme();
    }

    private void WikiLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开 Wiki 页面：{ex.Message}", "CIE", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        e.Handled = true;
    }

    private void ApplyTheme()
    {
        var colors = _isVioletTheme
            ? new Dictionary<string, string>
            {
                ["AppBackgroundBrush"] = "#F8F4FB", ["NavBackgroundBrush"] = "#24152D",
                ["CardBrush"] = "#FFFFFF", ["SurfaceBrush"] = "#F3EBF7", ["BorderBrushColor"] = "#D8C6E0",
                ["SurfaceAltBrush"] = "#EBDDF1", ["InputBrush"] = "#FFFFFF", ["MutedDimBrush"] = "#786582",
                ["AccentBrush"] = "#7C3FA1", ["AccentHoverBrush"] = "#633184", ["AccentLightBrush"] = "#985DB8",
                ["PrimaryTextBrush"] = "#35213F", ["SecondaryTextBrush"] = "#654F70", ["SubtleTextBrush"] = "#756180",
                ["BrandNameBrush"] = "#FFFFFF", ["MutedBrush"] = "#A58BAF", ["NavTextBrush"] = "#EDE2F2", ["OnAccentTextBrush"] = "#FFFFFF"
            }
            : _isBlueTheme
            ? new Dictionary<string, string>
            {
                ["AppBackgroundBrush"] = "#F3F8FC", ["NavBackgroundBrush"] = "#E7F2F9",
                ["CardBrush"] = "#FFFFFF", ["SurfaceBrush"] = "#EFF7FC", ["BorderBrushColor"] = "#C4DCEB",
                ["SurfaceAltBrush"] = "#DCECF6", ["InputBrush"] = "#FFFFFF", ["MutedDimBrush"] = "#6B8293",
                ["AccentBrush"] = "#287FAE", ["AccentHoverBrush"] = "#216C96", ["AccentLightBrush"] = "#358BB8",
                ["PrimaryTextBrush"] = "#19384E", ["SecondaryTextBrush"] = "#496579", ["SubtleTextBrush"] = "#627D90",
                ["BrandNameBrush"] = "#19384E", ["MutedBrush"] = "#557286", ["NavTextBrush"] = "#29465B", ["OnAccentTextBrush"] = "#FFFFFF"
            }
            : new Dictionary<string, string>
            {
                ["AppBackgroundBrush"] = "#F4F4F4", ["NavBackgroundBrush"] = "#101010",
                ["CardBrush"] = "#FFFFFF", ["SurfaceBrush"] = "#F1F1F1", ["BorderBrushColor"] = "#CCCCCC",
                ["SurfaceAltBrush"] = "#E8E8E8", ["InputBrush"] = "#FFFFFF", ["MutedDimBrush"] = "#666666",
                ["AccentBrush"] = "#111111", ["AccentHoverBrush"] = "#333333", ["AccentLightBrush"] = "#555555",
                ["PrimaryTextBrush"] = "#111111", ["SecondaryTextBrush"] = "#444444", ["SubtleTextBrush"] = "#555555",
                ["BrandNameBrush"] = "#FFFFFF", ["MutedBrush"] = "#666666", ["NavTextBrush"] = "#DDDDDD", ["OnAccentTextBrush"] = "#FFFFFF"
            };
        foreach (var (key, color) in colors)
            Resources[key] = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color));

        Resources["ThemeToggleHoverBrush"] = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(_isBlueTheme || _isVioletTheme ? "#111111" : "#287FAE"));
        VioletEasterEggText.Visibility = _isVioletTheme ? Visibility.Visible : Visibility.Collapsed;
        VioletThemeScene.Visibility = _isVioletTheme ? Visibility.Visible : Visibility.Collapsed;
        ManageInstanceFoldersButton.Content = _isVioletTheme ? "✿  分类管理" : "▤  分类管理";
        ThemeToggleButton.ToolTip = _isBlueTheme ? "当前为蓝白主题，点击切换到黑白主题" : _isVioletTheme ? "当前为紫罗兰主题，点击切换到黑白主题" : "当前为黑白主题，点击切换到蓝白主题";
        UpdateSakuraEffect();
        var logo = LoadBrandLogo(_isBlueTheme ? "CIE金属.png" : "CIE.png");
        if (logo is not null)
        {
            BrandLogoImage.Source = logo;
            BrandLogoImage.Visibility = Visibility.Visible;
            BrandLogoFallback.Visibility = Visibility.Collapsed;
        }
        else
        {
            BrandLogoImage.Source = null;
            BrandLogoImage.Visibility = Visibility.Collapsed;
            BrandLogoFallback.Visibility = Visibility.Visible;
        }
    }

    private static BitmapImage? LoadBrandLogo(string fileName)
    {
        // WPF Resource files are embedded in the application assembly and travel with CIE.
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri($"pack://application:,,,/Assets/{Uri.EscapeDataString(fileName)}", UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            return bitmap;
        }
        catch (IOException) { return null; }
        catch (System.Windows.Markup.XamlParseException) { return null; }
    }

    private void HomePage_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateSakuraEffect();

    private void UpdateSakuraEffect()
    {
        if (SakuraPetalCanvas is null) return;
        var shouldShow = IsLoaded && _isVioletTheme && HomePage.IsVisible;
        if (!shouldShow)
        {
            SakuraPetalCanvas.Visibility = Visibility.Collapsed;
            ClearSakuraPetals();
            return;
        }
        SakuraPetalCanvas.Visibility = Visibility.Visible;
        if (SakuraPetalCanvas.ActualWidth < 20 || SakuraPetalCanvas.ActualHeight < 20)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateSakuraEffect));
            return;
        }
        if (SakuraPetalCanvas.Children.Count == 0) CreateSakuraPetals();
    }

    private void CreateSakuraPetals()
    {
        const int petalCount = 24;
        var colors = new[] { Color.FromRgb(244, 177, 207), Color.FromRgb(235, 157, 195), Color.FromRgb(255, 211, 226) };
        for (var i = 0; i < petalCount; i++)
        {
            var width = 5 + _sakuraRandom.NextDouble() * 4;
            var height = 7 + _sakuraRandom.NextDouble() * 5;
            var petal = new Ellipse
            {
                Width = width,
                Height = height,
                Fill = new SolidColorBrush(colors[_sakuraRandom.Next(colors.Length)]),
                Opacity = 0.55 + _sakuraRandom.NextDouble() * 0.25,
                IsHitTestVisible = false,
                RenderTransform = new TranslateTransform()
            };
            var transform = (TranslateTransform)petal.RenderTransform;
            var state = new SakuraParticleState(petal, transform, TimeSpan.FromSeconds(8 + _sakuraRandom.NextDouble() * 7));
            petal.Tag = state;
            Canvas.SetLeft(petal, _sakuraRandom.NextDouble() * Math.Max(1, SakuraPetalCanvas.ActualWidth - width));
            SakuraPetalCanvas.Children.Add(petal);
            var startY = -16 + _sakuraRandom.NextDouble() * SakuraPetalCanvas.ActualHeight;
            AnimateSakuraFall(state, startY, petal.Opacity);
        }
    }

    private void AnimateSakuraFall(SakuraParticleState state, double startY, double opacity)
    {
        if (!SakuraPetalCanvas.IsVisible) return;
        state.Transform.BeginAnimation(TranslateTransform.YProperty, null);
        state.Transform.Y = startY;
        var fall = new DoubleAnimation(startY, SakuraPetalCanvas.ActualHeight + 16, state.FallDuration)
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        fall.Completed += (_, _) =>
        {
            if (!SakuraPetalCanvas.IsVisible) return;
            state.RespawnTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            state.RespawnTimer.Tick += (_, _) =>
            {
                state.RespawnTimer?.Stop();
                if (!SakuraPetalCanvas.IsVisible) return;
                Canvas.SetLeft(state.Petal, _sakuraRandom.NextDouble() * Math.Max(1, SakuraPetalCanvas.ActualWidth - state.Petal.Width));
                state.Transform.BeginAnimation(TranslateTransform.YProperty, null);
                state.Transform.Y = -state.Petal.Height;
                state.Petal.BeginAnimation(UIElement.OpacityProperty, null);
                state.Petal.Opacity = 0;
                state.Petal.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, opacity, TimeSpan.FromMilliseconds(700)));
                AnimateSakuraFall(state, -state.Petal.Height, opacity);
            };
            state.RespawnTimer.Start();
        };
        state.Transform.BeginAnimation(TranslateTransform.YProperty, fall);
    }

    private void ClearSakuraPetals()
    {
        foreach (var petal in SakuraPetalCanvas.Children.OfType<Ellipse>())
        {
            if (petal.Tag is SakuraParticleState state) state.RespawnTimer?.Stop();
            petal.BeginAnimation(UIElement.OpacityProperty, null);
            if (petal.RenderTransform is TranslateTransform transform)
                transform.BeginAnimation(TranslateTransform.YProperty, null);
        }
        SakuraPetalCanvas.Children.Clear();
    }

    private sealed class SakuraParticleState(Ellipse petal, TranslateTransform transform, TimeSpan fallDuration)
    {
        public Ellipse Petal { get; } = petal;
        public TranslateTransform Transform { get; } = transform;
        public TimeSpan FallDuration { get; } = fallDuration;
        public DispatcherTimer? RespawnTimer { get; set; }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        FitWindowToWorkArea();
        UpdateSakuraEffect();
        LoadDownloadSourcePreference();
        LoadGamePerformanceSettings();
        LoadInstances();
        await RefreshVersionsAsync();
        await ShowCurrentVersionAnnouncementAsync();
        _ = CheckLauncherUpdatesAsync(true, false);
    }

    private async void CheckLauncherUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        await CheckLauncherUpdatesAsync(true, true);
    }

    private async void ReleaseHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            LauncherUpdateStatusText.Text = "正在读取历史更新日志…";
            var history = await LauncherUpdateService.GetReleaseHistoryAsync();
            if (history.Count == 0)
            {
                LauncherUpdateStatusText.Text = "暂时没有可显示的历史更新日志。";
                return;
            }
            new ReleaseNotesWindow(history, false, _isBlueTheme, _isVioletTheme) { Owner = this }.ShowDialog();
            LauncherUpdateStatusText.Text = $"已加载 {history.Count} 个版本的更新日志。";
        }
        catch (Exception ex)
        {
            DiagnosticLogger.WriteError("读取历史更新日志失败", ex.ToString());
            LauncherUpdateStatusText.Text = "历史更新日志暂时无法读取，请检查网络后重试。";
            MessageBox.Show(this, $"读取更新日志失败：{ex.Message}", "历史更新日志", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async Task ShowCurrentVersionAnnouncementAsync()
    {
        var currentVersion = LauncherUpdateService.CurrentVersion.ToString(3);
        var announcedPath = Path.Combine(ProfileDirectory, "announced-release-version.txt");
        try
        {
            Directory.CreateDirectory(ProfileDirectory);
            if (File.Exists(announcedPath)
                && File.ReadAllText(announcedPath).Trim().Equals(currentVersion, StringComparison.OrdinalIgnoreCase))
                return;

            var history = await LauncherUpdateService.GetReleaseHistoryAsync();
            var release = history.FirstOrDefault(note => note.Version.Equals(currentVersion, StringComparison.OrdinalIgnoreCase));
            if (release is null) return;
            File.WriteAllText(announcedPath, currentVersion);
            new ReleaseNotesWindow([release], true, _isBlueTheme, _isVioletTheme) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            DiagnosticLogger.WriteError("显示版本更新公告失败", ex.ToString());
        }
    }

    private async Task CheckLauncherUpdatesAsync(bool promptToInstall, bool reportUpToDate)
    {
        if (_launcherUpdateCheckInProgress) return;
        var lastCheckPath = Path.Combine(ProfileDirectory, "last-launcher-update-check.txt");
        _launcherUpdateCheckInProgress = true;
        CheckLauncherUpdatesButton.IsEnabled = false;
        LauncherUpdateStatusText.Text = "正在检查 GitHub 更新…";
        try
        {
            Directory.CreateDirectory(ProfileDirectory);
            File.WriteAllText(lastCheckPath, DateTime.UtcNow.ToString("O"));
            var update = await LauncherUpdateService.CheckAsync();
            if (update is null)
            {
                LauncherUpdateStatusText.Text = $"CIE 已是最新版本（{LauncherUpdateService.CurrentVersion}）。";
                if (reportUpToDate)
                    MessageBox.Show(this, LauncherUpdateStatusText.Text, "检查更新", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            LauncherUpdateStatusText.Text = $"发现新版本 {update.Version}。";
            if (!promptToInstall) return;
            var releaseNotes = string.IsNullOrWhiteSpace(update.ReleaseNotes)
                ? "本次版本暂无更新说明。"
                : update.ReleaseNotes.Trim();
            if (releaseNotes.Length > 1200) releaseNotes = releaseNotes[..1200] + "…";
            if (MessageBox.Show(this,
                $"发现 CIE 新版本 {update.Version}，当前版本为 {LauncherUpdateService.CurrentVersion}。\n\n更新内容：\n{releaseNotes}\n\n现在下载并更新吗？更新完成后会重新启动 CIE。游戏、模组和存档不会更改。",
                "发现 CIE 更新", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes)
                return;

            var updaterPath = Path.Combine(AppContext.BaseDirectory, "CIEUpdater.exe");
            if (!File.Exists(updaterPath))
                throw new FileNotFoundException("当前安装缺少安全更新组件。请先用最新的 CIE 安装器更新一次，之后即可通过 GitHub 自动更新。", updaterPath);

            CheckLauncherUpdatesButton.Content = "正在下载…";
            LauncherUpdateStatusText.Text = "正在下载并验证更新包…";
            var downloaded = await LauncherUpdateService.DownloadAndVerifyAsync(update);
            var start = new ProcessStartInfo(updaterPath)
            {
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            start.ArgumentList.Add("--apply-update");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            start.ArgumentList.Add(AppContext.BaseDirectory);
            start.ArgumentList.Add(downloaded.PackagePath);
            start.ArgumentList.Add(downloaded.Sha256);
            using var updaterProcess = Process.Start(start) ?? throw new InvalidOperationException("无法启动 CIE 更新组件。");
            LauncherUpdateStatusText.Text = "更新已准备好，正在重新启动…";
            Close();
        }
        catch (Exception ex)
        {
            if (ex is HttpRequestException httpError && httpError.StatusCode == System.Net.HttpStatusCode.NotFound)
                LauncherUpdateStatusText.Text = "GitHub 尚无已发布版本；完成首次发布后即可自动更新。";
            else
            {
                DiagnosticLogger.WriteError("CIE 自动更新失败", ex.ToString());
                LauncherUpdateStatusText.Text = "更新检查或安装失败，请检查网络后重试。";
            }
            if (promptToInstall && !(ex is HttpRequestException notFound && notFound.StatusCode == System.Net.HttpStatusCode.NotFound))
                MessageBox.Show(this, $"CIE 更新没有完成：{ex.Message}", "更新失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _launcherUpdateCheckInProgress = false;
            if (IsLoaded)
            {
                CheckLauncherUpdatesButton.IsEnabled = true;
                CheckLauncherUpdatesButton.Content = "检查更新";
            }
        }
    }

    private void FitWindowToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        MinWidth = Math.Min(960, workArea.Width);
        MinHeight = Math.Min(620, workArea.Height);
        Width = Math.Min(1280, workArea.Width * 0.92);
        Height = Math.Min(780, workArea.Height * 0.92);
        Left = workArea.Left + (workArea.Width - Width) / 2;
        Top = workArea.Top + (workArea.Height - Height) / 2;
    }

    private void LoadDownloadSourcePreference()
    {
        var path = Path.Combine(ProfileDirectory, "download-source.txt");
        DownloadSource.Mode = File.Exists(path) ? File.ReadAllText(path).Trim().ToLowerInvariant() : "official";
        DownloadSourceComboBox.SelectedIndex = DownloadSource.Mode switch { "bmclapi" => 1, "tuna" => 2, _ => 0 };
        UpdateDownloadSourceHint();
    }

    private void DownloadSourceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || DownloadSourceComboBox.SelectedIndex < 0) return;
        DownloadSource.Mode = DownloadSourceComboBox.SelectedIndex switch { 1 => "bmclapi", 2 => "tuna", _ => "official" };
        Directory.CreateDirectory(ProfileDirectory);
        File.WriteAllText(Path.Combine(ProfileDirectory, "download-source.txt"), DownloadSource.Mode);
        UpdateDownloadSourceHint();
    }

    private void UpdateDownloadSourceHint()
    {
        DownloadSourceHintText.Text = DownloadSource.Mode switch
        {
            "bmclapi" => "中国内地推荐：BMCLAPI 优先，失败时自动尝试官方源。",
            "tuna" => "清华 TUNA 目前没有镜像 Minecraft 文件，自动使用官方源以避免下载 404。",
            _ => "官方源：直接连接 Mojang 与加载器官网。"
        };
    }

    private string GameSettingsPath => Path.Combine(ProfileDirectory, "game-options.json");

    private void LoadGamePerformanceSettings()
    {
        GamePerformanceSettings settings = new(144, false);
        try
        {
            if (File.Exists(GameSettingsPath))
                settings = System.Text.Json.JsonSerializer.Deserialize<GamePerformanceSettings>(File.ReadAllText(GameSettingsPath)) ?? settings;
        }
        catch { }
        _loadingGameSettings = true;
        GameFpsComboBox.SelectedItem = GameFpsComboBox.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(item => int.TryParse(item.Tag?.ToString(), out var fps) && fps == settings.MaxFps)
            ?? GameFpsComboBox.Items.Cast<ComboBoxItem>().FirstOrDefault();
        OptimizePerformanceCheckBox.IsChecked = settings.Optimize;
        _loadingGameSettings = false;
    }

    private void GamePerformanceSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingGameSettings || !IsLoaded) return;
        var fps = GameFpsComboBox.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out var value) ? value : 144;
        Directory.CreateDirectory(ProfileDirectory);
        File.WriteAllText(GameSettingsPath, System.Text.Json.JsonSerializer.Serialize(new GamePerformanceSettings(fps, OptimizePerformanceCheckBox.IsChecked == true)));
    }

    private async void RefreshVersionsButton_Click(object sender, RoutedEventArgs e) => await RefreshVersionsAsync();

    private async void InstallVersionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isInstalling) return;
        if (VersionsListView.SelectedItem is not MinecraftVersion version)
        {
            InstallStatusText.Text = "请先在版本列表中选择一个版本。";
            return;
        }

        _isInstalling = true;
        InstallVersionButton.IsEnabled = false;
        RefreshVersionsButton.IsEnabled = false;
        InstallProgressBar.Visibility = Visibility.Visible;
        InstallProgressBar.Value = 0;
        var progress = new Progress<InstallProgress>(state =>
        {
            InstallStatusText.Text = state.Message;
            InstallProgressBar.Value = state.Percent;
        });

        try
        {
            var loader = InstallLoaderComboBox.SelectedIndex switch { 1 => "Fabric", 2 => "Forge", _ => "原版" };
            var instanceKey = loader == "Fabric" ? version.Id + "-Fabric" : null;
            var installedLoader = await _installer.InstallAsync(version.Id, version.Url, progress, loader, instanceKey, installRoot: _installRoot);
            var installed = _catalog.RegisterLocal(version.Id, loader, installedLoader, instanceKey, _installRoot);
            LoadInstances();
            VersionComboBox.SelectedItem = _instances.Find(p => p.Id == installed.Id);
            GameStatusText.Text = $"Minecraft {version.Id}（{loader}）已安装。";
        }
        catch (Exception ex)
        {
            InstallStatusText.Text = $"安装失败：{ex.Message}。检查网络和磁盘空间后可重试。";
            InstallStatusText.Foreground = System.Windows.Media.Brushes.OrangeRed;
            ShowDiagnosticsPopup(null, ex);
        }
        finally
        {
            _isInstalling = false;
            InstallVersionButton.IsEnabled = true;
            RefreshVersionsButton.IsEnabled = true;
        }
    }

    private async Task RefreshVersionsAsync()
    {
        RefreshVersionsButton.IsEnabled = false;
        VersionsStatusText.Text = "正在从 Mojang 获取版本清单…";
        try
        {
            var manifest = await _versionService.GetManifestAsync();
            _latestReleaseId = manifest.Latest.Release;
            _versions = manifest.Versions;
            VersionsListView.ItemsSource = _versions;
            RefreshHomeInstances();
            VersionCategoryComboBox.SelectedIndex = 0;
            FilterVersions();
            VersionsStatusText.Text = $"已加载 {_versions.Count} 个版本。最新正式版：{manifest.Latest.Release}；最新快照：{manifest.Latest.Snapshot}。";
        }
        catch (Exception ex)
        {
            DiagnosticLogger.WriteError("版本清单下载失败", ex.ToString());
            VersionsStatusText.Text = $"版本清单加载失败：{ex.Message}\n请检查网络后点击“刷新版本”重试。";
            if (_versions.Count == 0)
                GameStatusText.Text = "无法加载版本列表，请检查网络连接。";
        }
        finally
        {
            RefreshVersionsButton.IsEnabled = true;
        }
    }

    private void VersionCategoryComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => FilterVersions();

    private void InstallLoaderComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LoaderChoiceHintText is null || InstallLoaderComboBox.SelectedItem is not ComboBoxItem item) return;
        LoaderChoiceHintText.Text = item.Content?.ToString() switch
        {
            var text when text?.StartsWith("Fabric", StringComparison.Ordinal) == true => "自动安装最新稳定 Fabric",
            var text when text?.StartsWith("Forge", StringComparison.Ordinal) == true => "自动安装推荐 Forge",
            _ => "新手推荐：原版 Minecraft"
        };
    }

    private void FilterVersions()
    {
        if (VersionsListView is null || VersionCategoryComboBox?.SelectedItem is not ComboBoxItem category) return;
        var label = category.Content?.ToString();
        IEnumerable<MinecraftVersion> filtered = label switch
        {
            "正式版" => _versions.Where(v => v.Type == "release"),
            "快照版" => _versions.Where(v => v.Type == "snapshot" && !IsSpecialVersion(v.Id)),
            "节日/特别版" => _versions.Where(v => IsSpecialVersion(v.Id)),
            _ => []
        };
        VersionsListView.ItemsSource = filtered.ToList();
        if (_versions.Count > 0)
            VersionsStatusText.Text = $"{label}：{((System.Collections.ICollection)VersionsListView.ItemsSource).Count} 个版本。最新正式版仍默认选中首页。";
    }

    private static bool IsSpecialVersion(string id) =>
        id.Contains("infinite", StringComparison.OrdinalIgnoreCase)
        || id.Contains("or_b", StringComparison.OrdinalIgnoreCase)
        || id.Contains("potato", StringComparison.OrdinalIgnoreCase)
        || id.Contains("vote", StringComparison.OrdinalIgnoreCase)
        || id.Contains("minecraftcomplete", StringComparison.OrdinalIgnoreCase);

    private async void ModsButton_Click(object sender, RoutedEventArgs e)
    {
        PageTitle.Text = "MOD 管理";
        HomePage.Visibility = Visibility.Collapsed;
        VersionsPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;
        DiagnosticsPage.Visibility = Visibility.Collapsed;
        ModsPage.Visibility = Visibility.Visible;
        InstancesPage.Visibility = Visibility.Collapsed;
        PlaceholderPage.Visibility = Visibility.Collapsed;
        await LoadModsAsync();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        PageTitle.Text = "设置";
        HomePage.Visibility = Visibility.Collapsed;
        VersionsPage.Visibility = Visibility.Collapsed;
        ModsPage.Visibility = Visibility.Collapsed;
        DiagnosticsPage.Visibility = Visibility.Collapsed;
        InstancesPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
        PlaceholderPage.Visibility = Visibility.Collapsed;
    }

    private void SafetyDeclarationButton_Click(object sender, RoutedEventArgs e)
    {
        new SafetyDeclarationWindow { Owner = this }.ShowDialog();
    }

    private void UninstallLauncherButton_Click(object sender, RoutedEventArgs e)
    {
        var installPath = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var marker = Path.Combine(installPath, ".cie-install-marker");
        var script = Path.Combine(installPath, "Uninstall-CIE.ps1");
        if (!File.Exists(marker) || !File.Exists(script))
        {
            MessageBox.Show(this, "此 CIE 副本没有安装标记，无法安全地自我删除。请从已安装的开始菜单或桌面快捷方式启动后再操作。", "无法删除 CIE", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new Window
        {
            Title = "删除 CIE 启动器", Owner = this, Width = 470, Height = 260,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#F3F8FC")!
        };
        var layout = new StackPanel { Margin = new Thickness(20) };
        layout.Children.Add(new TextBlock { Text = "这会删除 CIE 程序、玩家设置、皮肤和日志。", FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        layout.Children.Add(new TextBlock { Text = "导入的 PCL 原始 .minecraft 不会被删除。", Margin = new Thickness(0, 10, 0, 12), TextWrapping = TextWrapping.Wrap });
        var deleteGames = new CheckBox
        {
            Content = "同时删除 CIE 下载的游戏版本、MOD、设置和存档",
            Margin = new Thickness(0, 4, 0, 16),
            IsChecked = false
        };
        layout.Children.Add(deleteGames);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0) };
        var remove = new Button { Content = "删除 CIE", IsDefault = true, Padding = new Thickness(14, 7, 14, 7) };
        buttons.Children.Add(cancel); buttons.Children.Add(remove); layout.Children.Add(buttons);
        dialog.Content = layout;
        remove.Click += (_, _) => dialog.DialogResult = true;
        if (dialog.ShowDialog() != true) return;

        try
        {
            var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            var arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -ParentPid {Environment.ProcessId} -FromSettings -RemoveProfile";
            if (deleteGames.IsChecked == true) arguments += " -RemoveGameFiles";
            Process.Start(new ProcessStartInfo(powershell, arguments)
            {
                WorkingDirectory = Path.GetTempPath(),
                UseShellExecute = false,
                CreateNoWindow = true
            });
            MessageBox.Show(this, "卸载程序已准备就绪。CIE 将关闭，随后会移除程序文件。", "正在卸载 CIE", MessageBoxButton.OK, MessageBoxImage.Information);
            Close();
        }
        catch (Exception ex)
        {
            DiagnosticLogger.WriteError("启动自卸载程序失败", ex.ToString());
            MessageBox.Show(this, $"无法启动卸载程序：{ex.Message}", "卸载失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        PageTitle.Text = "故障排查";
        HomePage.Visibility = Visibility.Collapsed;
        VersionsPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;
        ModsPage.Visibility = Visibility.Collapsed;
        InstancesPage.Visibility = Visibility.Collapsed;
        PlaceholderPage.Visibility = Visibility.Collapsed;
        DiagnosticsPage.Visibility = Visibility.Visible;
        RefreshDiagnosticsButton_Click(this, new RoutedEventArgs());
    }

    private void RefreshDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        var profile = VersionComboBox.SelectedItem as InstanceProfile ?? SelectedModsInstance;
        DiagnosticsTextBox.Text = BuildDiagnosticReport(profile, null);
        DiagnosticsStatusText.Text = "已扫描本机环境和最近的启动器/游戏日志。内容只保留在本机，发送给他人前请检查是否包含个人路径或信息。";
    }

    private void CopyDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(DiagnosticsTextBox.Text); DiagnosticsStatusText.Text = "诊断摘要已复制；发送前请确认内容不含不想公开的信息。"; }
        catch (Exception ex) { DiagnosticsStatusText.Text = $"无法复制：{ex.Message}"; }
    }

    private void OpenDiagnosticsFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CIE", "logs");
        Directory.CreateDirectory(path);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }

    private string BuildDiagnosticReport(InstanceProfile? profile, Exception? currentError)
    {
        var lines = new List<string>
        {
            "CIE 本机诊断摘要",
            $"时间：{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}",
            $"启动器版本：{System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}",
            $"系统：{Environment.OSVersion}",
            $"系统架构：{System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}; 进程：{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}",
            $"可用内存上限：{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024)} MB",
            $".NET：{Environment.Version}"
        };
        if (profile is not null)
        {
            lines.Add($"版本：{profile.DisplayName}（Minecraft {profile.GameVersion} / {profile.Loader} {profile.LoaderVersion}）");
            lines.Add($"配置文件：{profile.VersionJsonPath}");
            lines.Add($"游戏目录：{(profile.Imported && profile.UsePclFiles ? Path.GetDirectoryName(profile.VersionJsonPath) : profile.GameDirectory)}");
        }
        if (currentError is not null) lines.Add($"本次错误：{currentError}");
        var appLogs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CIE", "logs");
        AddLogTail(lines, Path.Combine(appLogs, "last-error.txt"), "CIE 最近错误记录", 120);
        AddLogTail(lines, Path.Combine(appLogs, "last-launch-error.txt"), "CIE 启动错误日志", 120);
        if (profile is not null)
        {
            AddLogTail(lines, Path.Combine(profile.BaseDirectory, "installer-cache", "last-loader-install.log"), "Mod Loader 安装器日志", 120);
            AddLogTail(lines, Path.Combine(profile.BaseDirectory, "logs", "latest.log"), "Minecraft latest.log（末尾）", 100);
        }
        var combined = string.Join(Environment.NewLine, lines);
        lines.Add(""); lines.Add("初步建议：");
        if (Regex.IsMatch(combined, "UnsupportedClassVersionError|class file version", RegexOptions.IgnoreCase))
            lines.Add("• Java 版本可能不匹配：检查该 Minecraft/加载器所需 Java，并让 CIE 为此版本重新配置专用运行时。");
        if (Regex.IsMatch(combined, "OutOfMemoryError|GC overhead limit", RegexOptions.IgnoreCase))
            lines.Add("• 内存不足：关闭其他程序、减少高负载模组，并检查启动器的内存分配设置。");
        if (Regex.IsMatch(combined, "NoClassDefFoundError|ModResolutionException|missing or unsupported mandatory dependencies|depends on", RegexOptions.IgnoreCase))
            lines.Add("• 可能缺少前置或模组版本冲突：核对 Minecraft、加载器和模组要求，并暂时关闭最近添加的模组。");
        if (Regex.IsMatch(combined, "Connection timed out|Name or service not known|HttpRequestException|network", RegexOptions.IgnoreCase))
            lines.Add("• 可能是网络或下载源连接失败：检查网络后重试；不要删除未损坏的版本文件。");
        if (Regex.IsMatch(combined, "HTTP 404|404 \\(NotFound\\)|Response status code.*404", RegexOptions.IgnoreCase))
            lines.Add("• 下载地址返回 404：加载器版本或镜像中的文件可能不存在；请切回官方源重试，并把 last-error.txt 与下载地址发给求助对象。");
        if (Regex.IsMatch(combined, "Mod Loader 安装器失败|last-loader-install.log", RegexOptions.IgnoreCase))
            lines.Add("• 加载器安装器失败：请打开本版本 installer-cache/last-loader-install.log，查看安装器输出的具体原因。");
        if (lines[^1] == "初步建议：")
            lines.Add("• 暂未识别常见原因。可将本摘要和 CIE logs 文件夹中的日志发给可信任的求助对象。");
        return string.Join(Environment.NewLine, lines);
    }

    private static void AddLogTail(List<string> lines, string path, string title, int count)
    {
        lines.Add(""); lines.Add($"--- {title} ---");
        if (!File.Exists(path)) { lines.Add("（尚无此日志）"); return; }
        try { lines.AddRange(File.ReadLines(path).TakeLast(count)); }
        catch (Exception ex) { lines.Add($"（读取失败：{ex.Message}）"); }
    }

    private void ShowDiagnosticsPopup(InstanceProfile? profile, Exception error)
    {
        var diagnostic = BuildDiagnosticReport(profile, error);
        var errorLog = DiagnosticLogger.WriteError("启动或安装问题", diagnostic);
        if (!string.IsNullOrWhiteSpace(errorLog))
            diagnostic += Environment.NewLine + Environment.NewLine + "错误记录：" + errorLog;

        var reportPath = "";
        try
        {
            var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(downloads);
            reportPath = Path.Combine(downloads, $"CIE-诊断-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(reportPath, diagnostic);
            diagnostic += Environment.NewLine + Environment.NewLine + "诊断 TXT 已自动保存：" + reportPath;
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrWhiteSpace(errorLog))
                diagnostic += Environment.NewLine + Environment.NewLine + $"自动保存到下载文件夹失败：{ex.Message}{Environment.NewLine}完整记录仍保存在：{errorLog}";
        }

        var window = new Window { Title = "CIE 故障诊断", Owner = this, Width = 840, Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#F3F8FC")! };
        var layout = new Grid { Margin = new Thickness(16) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = new TextBlock { Text = "检测到启动或安装问题", FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
        Grid.SetRow(title, 0); layout.Children.Add(title);
        var report = new TextBox { Text = diagnostic, IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Padding = new Thickness(10) };
        Grid.SetRow(report, 1); layout.Children.Add(report);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var copy = new Button { Content = "复制诊断摘要", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        var open = new Button { Content = "打开诊断 TXT", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0), IsEnabled = File.Exists(reportPath) };
        var openFolder = new Button { Content = "打开日志目录", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        var close = new Button { Content = "关闭", Padding = new Thickness(12, 7, 12, 7), IsCancel = true };
        copy.Click += (_, _) => { Clipboard.SetText(report.Text); copy.Content = "已复制"; };
        open.Click += (_, _) => { if (File.Exists(reportPath)) Process.Start(new ProcessStartInfo(reportPath) { UseShellExecute = true }); };
        openFolder.Click += (_, _) => OpenDiagnosticsFolderButton_Click(this, new RoutedEventArgs());
        close.Click += (_, _) => window.Close();
        buttons.Children.Add(copy); buttons.Children.Add(open); buttons.Children.Add(openFolder); buttons.Children.Add(close);
        Grid.SetRow(buttons, 2); layout.Children.Add(buttons); window.Content = layout;
        window.ShowDialog();
    }

    private void LoadOfflineProfile()
    {
        Directory.CreateDirectory(ProfileDirectory);
        var skinsDirectory = Path.Combine(ProfileDirectory, "skins");
        Directory.CreateDirectory(skinsDirectory);
        var legacySkin = Path.Combine(ProfileDirectory, "offline-skin.png");
        if (File.Exists(legacySkin) && !File.Exists(Path.Combine(skinsDirectory, "offline-skin.png")))
            File.Copy(legacySkin, Path.Combine(skinsDirectory, "offline-skin.png"));
        var namePath = Path.Combine(ProfileDirectory, "offline-name.txt");
        if (File.Exists(namePath))
        {
            var saved = File.ReadAllText(namePath).Trim();
            if (Regex.IsMatch(saved, "^[A-Za-z0-9_]{3,16}$")) _offlineName = saved;
        }
        OfflineNameTextBox.Text = _offlineName;
        LoadPlayerHistory();
        var selectedSkinPath = Path.Combine(ProfileDirectory, "selected-skin.txt");
        var skinPath = File.Exists(selectedSkinPath) ? File.ReadAllText(selectedSkinPath).Trim() : "";
        if (!File.Exists(skinPath)) skinPath = Directory.EnumerateFiles(skinsDirectory, "*.png").FirstOrDefault() ?? "";
        if (File.Exists(skinPath)) ShowSkinPreview(skinPath);
    }

    private void SaveOfflineNameButton_Click(object sender, RoutedEventArgs e)
    {
        var name = OfflineNameTextBox.Text.Trim();
        if (!Regex.IsMatch(name, "^[A-Za-z0-9_]{3,16}$"))
        {
            AccountStatusText.Text = "昵称无效：请输入 3–16 位英文字母、数字或下划线。";
            return;
        }
        _offlineName = name;
        File.WriteAllText(Path.Combine(ProfileDirectory, "offline-name.txt"), name);
        AddPlayerHistory(name);
        AccountStatusText.Text = $"当前模式：离线单机（{name}）";
        GameStatusText.Text = $"离线玩家：{name}";
    }

    private void LoadPlayerHistory()
    {
        var path = Path.Combine(ProfileDirectory, "player-history.json");
        List<string> history = [];
        try { if (File.Exists(path)) history = System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? []; } catch { }
        PlayerHistoryComboBox.ItemsSource = history;
        PlayerHistoryComboBox.SelectedItem = history.FirstOrDefault(n => n.Equals(_offlineName, StringComparison.OrdinalIgnoreCase));
    }

    private void AddPlayerHistory(string name)
    {
        var path = Path.Combine(ProfileDirectory, "player-history.json");
        List<string> history = [];
        try { if (File.Exists(path)) history = System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? []; } catch { }
        history.RemoveAll(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        history.Insert(0, name);
        history = history.Where(n => Regex.IsMatch(n, "^[A-Za-z0-9_]{3,16}$")).Take(30).ToList();
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(history));
        PlayerHistoryComboBox.ItemsSource = history;
        PlayerHistoryComboBox.SelectedItem = name;
    }

    private void DeletePlayerHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (PlayerHistoryComboBox.SelectedItem is not string name) return;
        var path = Path.Combine(ProfileDirectory, "player-history.json");
        List<string> history = [];
        try { if (File.Exists(path)) history = System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? []; } catch { }
        history.RemoveAll(item => item.Equals(name, StringComparison.OrdinalIgnoreCase));
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(history));
        PlayerHistoryComboBox.ItemsSource = history;
        PlayerHistoryComboBox.SelectedItem = null;
        AccountStatusText.Text = $"已从历史列表删除 {name}；当前玩家昵称未更改。";
    }

    private void PlayerHistoryComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || PlayerHistoryComboBox.SelectedItem is not string name) return;
        OfflineNameTextBox.Text = name;
        _offlineName = name;
        File.WriteAllText(Path.Combine(ProfileDirectory, "offline-name.txt"), name);
        AccountStatusText.Text = $"当前模式：离线单机（{name}）";
        GameStatusText.Text = $"离线玩家：{name}";
    }

    private void ChooseSkinButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "选择 Minecraft 皮肤 PNG", Filter = "PNG 图片 (*.png)|*.png" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var bitmap = new BitmapImage(new Uri(dialog.FileName));
            if (bitmap.PixelWidth != 64 || bitmap.PixelHeight is not (64 or 32))
            {
                SkinStatusText.Text = "皮肤尺寸须为 64×64 或旧版 64×32 PNG。";
                return;
            }
            var skinsDirectory = Path.Combine(ProfileDirectory, "skins");
            Directory.CreateDirectory(skinsDirectory);
            var destination = Path.Combine(skinsDirectory, Path.GetFileName(dialog.FileName));
            File.Copy(dialog.FileName, destination, true);
            File.WriteAllText(Path.Combine(ProfileDirectory, "selected-skin.txt"), destination);
            ShowSkinPreview(destination);
        }
        catch (Exception ex) { SkinStatusText.Text = $"无法读取图片：{ex.Message}"; }
    }

    private void ShowSkinPreview(string path)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.UriSource = new Uri(path);
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.EndInit();
        SkinPreviewImage.Source = new CroppedBitmap(bitmap, new System.Windows.Int32Rect(8, 8, 8, 8));
        SkinStatusText.Text = $"当前预览：{Path.GetFileName(path)}（离线模式本地预览）";
    }

    private void OpenSkinWardrobeButton_Click(object sender, RoutedEventArgs e)
    {
        var skins = Path.Combine(ProfileDirectory, "skins");
        Directory.CreateDirectory(skins);
        var dialog = new Window { Title = "皮肤衣柜", Owner = this, Width = 520, Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#20242D")! };
        var layout = new DockPanel { Margin = new Thickness(18) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var upload = new Button { Content = "上传皮肤 PNG", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        var apply = new Button { Content = "使用所选皮肤", Padding = new Thickness(12, 7, 12, 7) };
        var delete = new Button { Content = "删除皮肤", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom); buttons.Children.Add(delete); buttons.Children.Add(upload); buttons.Children.Add(apply); layout.Children.Add(buttons);
        var list = new ListBox { Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#292D36")!, Foreground = System.Windows.Media.Brushes.White };
        layout.Children.Add(list); dialog.Content = layout;
        void Refresh()
        {
            list.Items.Clear();
            var selectedPath = File.Exists(Path.Combine(ProfileDirectory, "selected-skin.txt"))
                ? File.ReadAllText(Path.Combine(ProfileDirectory, "selected-skin.txt")).Trim() : "";
            var fullSelectedPath = string.IsNullOrWhiteSpace(selectedPath) ? "" : Path.GetFullPath(selectedPath);
            foreach (var path in Directory.EnumerateFiles(skins, "*.png").OrderBy(item => Path.GetFileName(item)))
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4) };
                row.Children.Add(new Image { Source = CreateSkinPreview(path), Width = 64, Height = 64, Margin = new Thickness(0, 0, 12, 0) });
                row.Children.Add(new TextBlock { Text = Path.GetFileName(path), VerticalAlignment = VerticalAlignment.Center });
                var item = new ListBoxItem { Content = row, Tag = Path.GetFileName(path) };
                list.Items.Add(item);
                if (fullSelectedPath.Length > 0 && Path.GetFullPath(path).Equals(fullSelectedPath, StringComparison.OrdinalIgnoreCase)) list.SelectedItem = item;
            }
        }
        Refresh();
        upload.Click += (_, _) => { ChooseSkinButton_Click(sender, e); Refresh(); };
        apply.Click += (_, _) =>
        {
            if (list.SelectedItem is not ListBoxItem item || item.Tag is not string file) return;
            var path = Path.Combine(skins, file);
            File.WriteAllText(Path.Combine(ProfileDirectory, "selected-skin.txt"), path);
            ShowSkinPreview(path); dialog.Close();
        };
        delete.Click += (_, _) =>
        {
            if (list.SelectedItem is not ListBoxItem item || item.Tag is not string file) return;
            var path = Path.GetFullPath(Path.Combine(skins, file));
            if (!Path.GetDirectoryName(path)!.Equals(Path.GetFullPath(skins), StringComparison.OrdinalIgnoreCase)) return;
            if (MessageBox.Show(dialog, $"删除皮肤“{item.Name}”？", "删除皮肤", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            File.Delete(path);
            var selectedSkin = Path.Combine(ProfileDirectory, "selected-skin.txt");
            if (File.Exists(selectedSkin) && Path.GetFullPath(File.ReadAllText(selectedSkin).Trim()).Equals(path, StringComparison.OrdinalIgnoreCase))
            {
                var next = Directory.EnumerateFiles(skins, "*.png").FirstOrDefault();
                if (next is null) { File.Delete(selectedSkin); SkinPreviewImage.Source = null; SkinStatusText.Text = "衣柜中还没有皮肤。"; }
                else { File.WriteAllText(selectedSkin, next); ShowSkinPreview(next); }
            }
            Refresh();
        };
        list.MouseDoubleClick += (_, _) => apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.ShowDialog();
    }

    private static BitmapSource CreateSkinPreview(string path)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit(); bitmap.UriSource = new Uri(path); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.EndInit();
        var face = new CroppedBitmap(bitmap, new System.Windows.Int32Rect(8, 8, 8, 8));
        var scaled = new System.Windows.Media.Imaging.TransformedBitmap(face, new System.Windows.Media.ScaleTransform(8, 8));
        scaled.Freeze();
        return scaled;
    }

    private string GetSelectedInstanceId() => (VersionComboBox.SelectedItem as InstanceProfile)?.GameVersion ?? "";

    private InstanceProfile? SelectedInstance => InstancesListView?.SelectedItem as InstanceProfile;

    private InstanceProfile? SelectedModsInstance => ModsInstanceComboBox?.SelectedItem as InstanceProfile;

    private void RefreshHomeInstances()
    {
        var previous = (VersionComboBox.SelectedItem as InstanceProfile)?.Id;
        VersionComboBox.ItemsSource = _instances;
        VersionComboBox.SelectedItem = _instances.FirstOrDefault(p => p.Id == previous)
            ?? _instances.FirstOrDefault();
        var hasInstances = _instances.Count > 0;
        HomeLaunchButton.Content = hasInstances ? "▶   启动游戏" : "前往安装游戏版本";
        GameStatusText.Text = hasInstances
            ? $"已安装 {_instances.Count} 个游戏版本"
            : "还没有已安装版本；点击左侧按钮开始安装。";
    }

    private string GetModsDirectory()
    {
        var profile = SelectedModsInstance ?? SelectedInstance ?? _catalog.FindByGameVersion(GetSelectedInstanceId());
        return GetModsDirectory(profile);
    }

    private string GetModsDirectory(InstanceProfile? profile)
    {
        if (profile?.Imported == true && profile.UsePclFiles)
        {
            var versionMods = Path.Combine(Path.GetDirectoryName(profile.VersionJsonPath)!, "mods");
            var sharedMods = Path.Combine(profile.BaseDirectory, "mods");
            return Directory.Exists(versionMods) || !Directory.Exists(sharedMods) ? versionMods : sharedMods;
        }
        return profile?.GameDirectory is { Length: > 0 } gameDirectory
            ? Path.Combine(gameDirectory, "mods")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CIE", "instances", GetSelectedInstanceId(), "mods");
    }

    private async Task LoadModsAsync()
    {
        if (ModsInstanceComboBox.ItemsSource is null || !ReferenceEquals(ModsInstanceComboBox.ItemsSource, _instances))
            ModsInstanceComboBox.ItemsSource = _instances;
        if (SelectedModsInstance is null && _instances.Count > 0)
            ModsInstanceComboBox.SelectedItem = (VersionComboBox.SelectedItem as InstanceProfile) ?? _instances[0];
        var profile = SelectedModsInstance;
        if (profile is null)
        {
            ModsListView.ItemsSource = null;
            ModsSourceComboBox.IsEnabled = false;
            ModsStatusText.Text = "还没有已安装版本。请先到版本管理页安装，或在已安装版本页导入 PCL2。";
            return;
        }
        var sourceIndex = profile.Imported && profile.UsePclFiles ? 1 : 0;
        ModsSourceComboBox.IsEnabled = profile.Imported;
        if (ModsSourceComboBox.SelectedIndex != sourceIndex) ModsSourceComboBox.SelectedIndex = sourceIndex;
        var version = profile.GameVersion;
        var directory = GetModsDirectory();
        Directory.CreateDirectory(directory);
        var mods = Directory.EnumerateFiles(directory)
            .Where(p => p.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
            .Select(p => InspectMod(p, version)).ToList();
        CheckModDependenciesAndOrder(mods);
        ModsStatusText.Text = "正在读取 MOD 信息并检查可识别的 Modrinth 更新…";
        ModsListView.ItemsSource = mods;
        var logoMods = mods.Where(m => !string.IsNullOrWhiteSpace(m.ModrinthProjectId)).ToList();
        await Parallel.ForEachAsync(logoMods, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (mod, cancellationToken) =>
        {
            try
            {
                var projectId = mod.ModrinthProjectId!;
                if (!_modrinthIconCache.TryGetValue(projectId, out var iconUrl))
                {
                    using var iconRequest = new HttpRequestMessage(HttpMethod.Get, $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(projectId)}");
                    iconRequest.Headers.UserAgent.ParseAdd("CIE-Launcher/0.1.0 (desktop launcher)");
                    using var iconResponse = await ModrinthClient.SendAsync(iconRequest, cancellationToken);
                    iconResponse.EnsureSuccessStatusCode();
                    using var iconJson = System.Text.Json.JsonDocument.Parse(await iconResponse.Content.ReadAsStreamAsync(cancellationToken));
                    iconUrl = iconJson.RootElement.TryGetProperty("icon_url", out var icon) && icon.ValueKind == System.Text.Json.JsonValueKind.String
                        ? icon.GetString() ?? "" : "";
                    _modrinthIconCache.TryAdd(projectId, iconUrl);
                }
                mod.IconUrl = string.IsNullOrWhiteSpace(iconUrl) ? null : iconUrl;
            }
            catch { }
        });
        foreach (var mod in mods.Where(m => m.Enabled && !string.IsNullOrWhiteSpace(m.ModrinthProjectId)))
        {
            try
            {
                var game = Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(new[] { version }));
                var loaderFilter = GetModrinthLoader(profile);
                var loaderQuery = string.IsNullOrWhiteSpace(loaderFilter) ? "" : $"&loaders={Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(new[] { loaderFilter }))}";
                using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(mod.ModrinthProjectId!)}/version?game_versions={game}{loaderQuery}");
                request.Headers.UserAgent.ParseAdd("CIE-Launcher/0.1.0 (desktop launcher)");
                using var response = await ModrinthClient.SendAsync(request);
                response.EnsureSuccessStatusCode();
                using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
                var latest = json.RootElement.EnumerateArray().FirstOrDefault();
                if (latest.ValueKind == System.Text.Json.JsonValueKind.Object
                    && latest.TryGetProperty("version_number", out var latestVersion))
                    mod.UpdateStatus = latestVersion.GetString() == mod.ModVersion ? "已是最新" : $"可更新：{latestVersion.GetString()}";
                else mod.UpdateStatus = "未找到匹配版本";
            }
            catch { mod.UpdateStatus = "暂时无法检查"; }
        }
        ModsListView.Items.Refresh();
        ModsStatusText.Text = mods.Count == 0
            ? $"{profile.DisplayName}：尚未发现 MOD。{(profile.UsePclFiles ? "请将 .jar 放入 PCL 的 .minecraft\\mods 文件夹。" : "请将 .jar 放入 CIE 独立 mods 文件夹。") }"
            : $"{profile.DisplayName}：发现 {mods.Count} 个 MOD（{mods.Count(m => m.Enabled)} 个启用）。{(profile.UsePclFiles ? "正在使用 PCL 原目录，开关会直接影响 PCL 文件。" : "MOD、设置与存档由 CIE 独立管理。")}";
    }

    private async void ModsTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || ModsTabs.SelectedIndex != 1 || ModrinthResultsListView.Items.Count > 0)
            return;
        await LoadRecommendedModsAsync();
    }

    private async void ModsInstanceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && ModsPage.Visibility == Visibility.Visible && ModsInstanceComboBox.SelectedItem is not null)
        {
            await LoadModsAsync();
            _modrinthHits = []; _selectedModrinthVersion = null;
            ModrinthResultsListView.ItemsSource = null;
            ModrinthInstallButton.IsEnabled = false; ModrinthWikiButton.IsEnabled = false;
            ModrinthDependencyText.Text = "目标版本已切换，请重新搜索以获取对应版本和加载器的模组。";
            ModrinthSearchStatusText.Text = $"当前目标：{SelectedModsInstance?.DisplayName}。";
            if (ModsTabs.SelectedIndex == 1) await LoadRecommendedModsAsync();
        }
    }

    private async void ModsSourceComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var profile = SelectedModsInstance;
        if (!IsLoaded || ModsPage.Visibility != Visibility.Visible || profile is null) return;
        var usePcl = profile.Imported && ModsSourceComboBox.SelectedIndex == 1;
        if (profile.UsePclFiles == usePcl) return;
        profile.UsePclFiles = usePcl;
        _catalog.Save(_instances);
        await LoadModsAsync();
    }

    private async void ToggleModButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ModEntry mod) return;
        var destination = mod.Enabled ? mod.Path + ".disabled" : mod.Path[..^".disabled".Length];
        File.Move(mod.Path, destination, true);
        await LoadModsAsync();
    }

    private void OpenModsFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedModsInstance is null) { ModsStatusText.Text = "请先选择一个已安装版本。"; return; }
        var directory = GetModsDirectory();
        Directory.CreateDirectory(directory);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(directory) { UseShellExecute = true });
    }

    private async void ModrinthSearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ModrinthSearchTextBox.Text))
        {
            await LoadRecommendedModsAsync();
            return;
        }

        var profile = SelectedModsInstance;
        if (profile is null) { ModrinthSearchStatusText.Text = "请先安装或导入一个版本，再搜索兼容模组。"; return; }
        var query = ModrinthSearchTextBox.Text.Trim();
        try
        {
            ModrinthSearchStatusText.Text = $"正在搜索 Minecraft {profile.GameVersion}（{profile.Loader}）兼容模组…";
            var facetJson = BuildModrinthFacets(profile);
            if (ContainsChinese(query))
            {
                var mcmodEntries = await SearchMcmodEntriesAsync(query);
                if (mcmodEntries.Count > 0)
                {
                    ModrinthSearchStatusText.Text = $"MC 百科找到 {mcmodEntries.Count} 个中文词条，正在匹配可自动安装的兼容版本…";
                    _modrinthHits = await BuildChineseModResultsAsync(mcmodEntries, facetJson);
                    ModrinthResultsListView.ItemsSource = _modrinthHits;
                    ModrinthResultsListView.SelectedItem = null;
                    _selectedModrinthVersion = null;
                    ModrinthDependencyText.Text = "选择条目查看适配版本、前置模组或 MC 百科下载方式。";
                    ModrinthInstallButton.IsEnabled = false; ModrinthWikiButton.IsEnabled = false;
                    ModrinthSearchStatusText.Text = _modrinthHits.Count == 0
                        ? "没有找到结果。请尝试更短的中文名称或英文模组名。"
                        : $"优先显示 MC 百科中文结果，共 {_modrinthHits.Count} 项；名称按“中文（英文）”显示。";
                    return;
                }
            }

            var terms = GetModrinthSearchTerms(query);
            var batches = await Task.WhenAll(terms.Select(term => SearchModrinthProjectsAsync(term, facetJson)));
            _modrinthHits = batches.SelectMany(hits => hits)
                .GroupBy(hit => hit.ProjectId, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Take(100)
                .ToList();
            ModrinthResultsListView.ItemsSource = _modrinthHits;
            ModrinthResultsListView.SelectedItem = null;
            ModrinthDependencyText.Text = "选择模组查看适配版本与必需前置。";
            ModrinthInstallButton.IsEnabled = false; ModrinthWikiButton.IsEnabled = false; _selectedModrinthVersion = null;
            ModrinthSearchStatusText.Text = _modrinthHits.Count == 0
                ? "没有找到支持此 Minecraft 版本与加载器的模组。"
                : $"找到 {_modrinthHits.Count} 个兼容结果；已搜索输入词及常见英文名称。";
        }
        catch (Exception ex)
        {
            DiagnosticLogger.WriteError("模组搜索失败", ex.ToString());
            ModrinthSearchStatusText.Text = $"搜索失败：{ex.Message}。请检查网络后重试。";
        }
    }

    private async Task LoadRecommendedModsAsync()
    {
        var profile = SelectedModsInstance;
        if (profile is null)
        {
            ModrinthSearchStatusText.Text = "请先安装或导入一个版本，再查看兼容推荐。";
            return;
        }
        try
        {
            ModrinthSearchStatusText.Text = $"正在按下载量加载 Minecraft {profile.GameVersion}（{profile.Loader}）兼容模组…";
            var hits = await SearchModrinthProjectsAsync("", BuildModrinthFacets(profile), "downloads");
            if (!ReferenceEquals(profile, SelectedModsInstance)) return;
            _modrinthHits = hits;
            ModrinthResultsListView.ItemsSource = _modrinthHits;
            ModrinthResultsListView.SelectedItem = null;
            _selectedModrinthVersion = null;
            _modrinthPrerequisiteNames = [];
            ModrinthInstallButton.IsEnabled = false; ModrinthWikiButton.IsEnabled = false;
            ModrinthDependencyText.Text = "推荐列表按 Modrinth 下载量从高到低排列；选择模组查看适配版本与必需前置。";
            ModrinthSearchStatusText.Text = $"当前版本兼容的热门模组（按下载量排序，共 {_modrinthHits.Count} 项），可向下滚动浏览。";
        }
        catch (Exception ex)
        {
            DiagnosticLogger.WriteError("加载热门模组失败", ex.ToString());
            ModrinthSearchStatusText.Text = $"热门推荐暂时无法读取：{ex.Message}。请检查网络后重试。";
        }
    }

    private void ModrinthSearchTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        e.Handled = true;
        ModrinthSearchButton_Click(sender, e);
    }

    private async void ModrinthResultsListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModrinthResultsListView.SelectedItem is not ModrinthProjectHit hit || SelectedModsInstance is not { } profile) return;
        _selectedModrinthVersion = null;
        _modrinthPrerequisiteNames = [];
        ModrinthInstallButton.IsEnabled = false;
        ModrinthWikiButton.Content = "查看下载方式";
        ModrinthWikiButton.IsEnabled = !string.IsNullOrWhiteSpace(hit.DownloadUrl ?? hit.WikiUrl);
        if (string.IsNullOrWhiteSpace(hit.ProjectId))
        {
            ModrinthDependencyText.Text = "此条目目前没有可从 Modrinth 自动安装的兼容文件。请打开 MC 百科下载方式页确认授权状态和作者来源，再将 .jar 拖入已安装模组页。";
            return;
        }

        ModrinthDependencyText.Text = "正在检查适配版本与前置模组…";
        try
        {
            var versionsTask = GetModrinthVersionsAsync(hit.ProjectId, profile);
            var mcmodTask = string.IsNullOrWhiteSpace(hit.WikiUrl)
                ? FindMcmodEntryAsync(hit)
                : Task.FromResult<McmodSearchHit?>(null);
            await Task.WhenAll(versionsTask, mcmodTask);
            if (!ReferenceEquals(ModrinthResultsListView.SelectedItem, hit)) return;
            var mcmod = mcmodTask.Result;
            if (mcmod is not null)
            {
                hit.WikiUrl = mcmod.WikiUrl;
                hit.DownloadUrl = mcmod.DownloadUrl;
                if (!string.IsNullOrWhiteSpace(mcmod.ChineseTitle))
                    hit.Title = FormatLocalizedModName(mcmod.ChineseTitle,
                        string.IsNullOrWhiteSpace(mcmod.EnglishTitle) ? hit.EnglishTitle : mcmod.EnglishTitle);
                ModrinthWikiButton.IsEnabled = true;
            }
            var versions = versionsTask.Result;
            _selectedModrinthVersion = versions.FirstOrDefault();
            if (_selectedModrinthVersion is null)
            {
                ModrinthDependencyText.Text = "当前 Minecraft 版本与加载器没有可用文件。";
                return;
            }
            var required = _selectedModrinthVersion.Dependencies.Where(d => d.DependencyType == "required").ToList();
            _modrinthPrerequisiteNames = await ResolveDependencyNamesAsync(required);
            if (!ReferenceEquals(ModrinthResultsListView.SelectedItem, hit)) return;
            var optionalCount = _selectedModrinthVersion.Dependencies.Count(d => d.DependencyType == "optional");
            ModrinthDependencyText.Text = $"适配版本：{_selectedModrinthVersion.VersionNumber}（MC {profile.GameVersion} / {profile.Loader}）。"
                + (required.Count == 0 ? "必需前置：无。" : $"必需前置：{string.Join("、", _modrinthPrerequisiteNames)}。")
                + (optionalCount > 0 ? $"另有 {optionalCount} 个可选依赖。" : "");
            ModrinthInstallButton.IsEnabled = !profile.Loader.Equals("原版", StringComparison.OrdinalIgnoreCase);
            if (!ModrinthInstallButton.IsEnabled)
                ModrinthDependencyText.Text += " 请先安装 Fabric、Forge 或其他模组加载器版本。";
        }
        catch (Exception ex)
        {
            ModrinthDependencyText.Text = $"无法读取兼容版本：{ex.Message}";
        }
    }

    private async void ModrinthInstallButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedModsInstance is not { } profile || _selectedModrinthVersion is null) return;
        try
        {
            var includePrerequisites = true;
            if (_modrinthPrerequisiteNames.Count > 0)
            {
                includePrerequisites = MessageBox.Show(this,
                    $"此模组需要以下前置：\n\n{string.Join("、", _modrinthPrerequisiteNames)}\n\n是否一并下载？",
                    "需要前置模组", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
            }
            ModrinthInstallButton.IsEnabled = false;
            ModrinthSearchStatusText.Text = includePrerequisites ? "正在安装模组和所选前置…" : "正在安装所选模组…";
            var count = await InstallModrinthDependencyTreeAsync(_selectedModrinthVersion, profile,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase), includePrerequisites);
            ModrinthSearchStatusText.Text = $"安装完成：写入 {count} 个模组文件到 {profile.DisplayName}。";
            await LoadModsAsync();
        }
        catch (Exception ex) { DiagnosticLogger.WriteError("Modrinth 模组安装失败", ex.ToString()); ModrinthSearchStatusText.Text = $"安装失败：{ex.Message}"; }
        finally { ModrinthInstallButton.IsEnabled = _selectedModrinthVersion is not null; }
    }

    private void ModrinthWikiButton_Click(object sender, RoutedEventArgs e)
    {
        if (ModrinthResultsListView.SelectedItem is not ModrinthProjectHit hit) return;
        var url = hit.DownloadUrl ?? hit.WikiUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void ModsPage_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void ModsPage_Drop(object sender, DragEventArgs e)
    {
        if (SelectedModsInstance is not { } profile) { ModsStatusText.Text = "先选择要安装模组的游戏版本，再拖入 .jar 文件。"; return; }
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        var jars = files.Where(f => File.Exists(f) && f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (jars.Length == 0) { ModsStatusText.Text = "这里只接受 .jar 模组文件。"; return; }
        try
        {
            var target = GetModsDirectory(); Directory.CreateDirectory(target);
            foreach (var jar in jars) File.Copy(jar, Path.Combine(target, Path.GetFileName(jar)), true);
            ModsStatusText.Text = $"已安装 {jars.Length} 个模组到 {profile.DisplayName}。正在刷新列表…";
            await LoadModsAsync();
        }
        catch (Exception ex) { DiagnosticLogger.WriteError("本地模组安装失败", ex.ToString()); ModsStatusText.Text = $"安装模组失败：{ex.Message}"; }
    }

    private void HomePage_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void ImportModpackButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 Minecraft 整合包",
            Filter = "整合包 ZIP 或 MRPACK (*.zip;*.mrpack)|*.zip;*.mrpack|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true) _ = InstallModrinthPackAsync(dialog.FileName);
    }

    private void ModpackDrop_DragOver(object sender, DragEventArgs e)
    {
        var files = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null;
        e.Effects = files?.Any(path => path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)) == true ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void ModpackDrop_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        var archive = files.FirstOrDefault(path => File.Exists(path)
            && (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)));
        if (archive is null) { InstallStatusText.Text = "请拖入 .zip 或 .mrpack 整合包。"; return; }
        await InstallModrinthPackAsync(archive);
    }

    private async void HomePage_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        var archive = files.FirstOrDefault(f => File.Exists(f)
            && (f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)));
        if (archive is null) { GameStatusText.Text = "主页支持拖入 .zip 或 .mrpack 整合包。"; return; }
        await InstallModrinthPackAsync(archive);
    }

    private void HomeButton_Click(object sender, RoutedEventArgs e) => ShowHomePage();

    private void VersionsButton_Click(object sender, RoutedEventArgs e)
    {
        PageTitle.Text = "版本管理";
        HomePage.Visibility = Visibility.Collapsed;
        DiagnosticsPage.Visibility = Visibility.Collapsed;
        VersionsPage.Visibility = Visibility.Visible;
        SettingsPage.Visibility = Visibility.Collapsed;
        ModsPage.Visibility = Visibility.Collapsed;
        InstancesPage.Visibility = Visibility.Collapsed;
        PlaceholderPage.Visibility = Visibility.Collapsed;
    }

    private void InstancesButton_Click(object sender, RoutedEventArgs e)
    {
        PageTitle.Text = "已安装版本";
        HomePage.Visibility = Visibility.Collapsed;
        DiagnosticsPage.Visibility = Visibility.Collapsed;
        VersionsPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;
        ModsPage.Visibility = Visibility.Collapsed;
        InstancesPage.Visibility = Visibility.Visible;
        PlaceholderPage.Visibility = Visibility.Collapsed;
        LoadInstances();
    }

    private void LoadInstances()
    {
        var savedProfiles = _catalog.Load();
        var profilesChanged = false;
        var defaultInstancesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CIE", "instances");
        foreach (var profile in savedProfiles)
        {
            var ownedRoot = profile.Imported ? defaultInstancesRoot
                : string.IsNullOrWhiteSpace(profile.InstallRootDirectory) ? defaultInstancesRoot : profile.InstallRootDirectory;
            try
            {
                if (!File.Exists(profile.VersionJsonPath)) continue;
                if (!profile.Imported && !SamePath(profile.GameDirectory, profile.BaseDirectory)) continue;
                if (!IsPathInside(profile.GameDirectory, ownedRoot)) continue;
                Directory.CreateDirectory(profile.GameDirectory);
                var ownershipMarker = Path.Combine(profile.GameDirectory, ".cie-instance-marker");
                if (!File.Exists(ownershipMarker)) File.WriteAllText(ownershipMarker, "CIE managed instance");
            }
            catch { }
        }
        foreach (var profile in savedProfiles.Where(p => p.Imported))
        {
            if (_catalog.RefreshImportedMetadata(profile)) profilesChanged = true;
            if (!profile.SourceModeConfigured)
            {
                profile.UsePclFiles = true;
                profile.SourceModeConfigured = true;
                profilesChanged = true;
            }
        }
        if (profilesChanged) _catalog.Save(savedProfiles);
        _instances = savedProfiles
            .Where(p => File.Exists(p.VersionJsonPath))
            .OrderByDescending(p => p.LastPlayed)
            .ThenBy(p => p.GameVersion, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var profile in _instances)
            profile.IconSource = LoadInstanceIcon(profile) ?? CategoryManagerWindow.DefaultFolderIcon();
        InstancesListView.ItemsSource = _instances;
        RefreshInstanceFolderChoices();
        RefreshHomeInstances();
        ModsInstanceComboBox.ItemsSource = _instances;
        if (SelectedModsInstance is null || !_instances.Any(p => p.Id == SelectedModsInstance.Id))
            ModsInstanceComboBox.SelectedItem = _instances.FirstOrDefault();
        InstancesStatusText.Text = _instances.Count == 0
            ? "还没有已安装版本。请先安装，或导入 PCL2 的 .minecraft 文件夹。"
            : $"已发现 {_instances.Count} 个可启动版本。导入时会为每个版本复制一份独立 MOD 文件夹。";
    }

    private void ImportMinecraftFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择 PCL2 的 .minecraft 文件夹", Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var imported = _catalog.ImportMinecraftFolder(dialog.FolderName);
            LoadInstances();
            InstancesStatusText.Text = $"已导入 {imported.Count} 个版本。原 PCL2 文件未移动或删除；MOD 已复制到各自独立目录。";
        }
        catch (Exception ex) { DiagnosticLogger.WriteError("PCL 版本导入失败", ex.ToString()); InstancesStatusText.Text = $"导入失败：{ex.Message}"; }
    }

    private void InstancesListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedInstance is { } profile)
        {
            ModsStatusText.Text = $"当前管理：{profile.DisplayName}（MOD 与其他实例隔离）";
            if (profile.Imported)
            {
                var gameDirectory = profile.UsePclFiles ? Path.GetDirectoryName(profile.VersionJsonPath)! : profile.GameDirectory;
                InstancesStatusText.Text = profile.UsePclFiles
                    ? $"PCL 版本目录：{gameDirectory}。将沿用此版本的 MOD、设置、存档和 PCL Java。原 PCL 文件不会被卸载。"
                    : $"来自 PCL2：{profile.BaseDirectory}。当前使用 CIE 独立游戏目录与 MOD 文件。";
            }
            else
            {
                InstancesStatusText.Text = $"CIE 独立版本：{profile.DisplayName}。MOD、设置、存档与 Java 均按版本隔离。";
            }
        }
    }

    private string InstanceFoldersPath => Path.Combine(ProfileDirectory, "version-folders.json");

    private List<string> LoadInstanceFolders()
    {
        try { return File.Exists(InstanceFoldersPath) ? System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(InstanceFoldersPath)) ?? [] : []; }
        catch { return []; }
    }

    private void RefreshInstanceFolderChoices()
    {
        if (InstanceFolderComboBox is null) return;
        var selected = InstanceFolderComboBox.SelectedItem as string ?? "全部版本";
        var folders = LoadInstanceFolders();
        var choices = new[] { "全部版本" }.Concat(folders).ToList();
        InstanceFolderComboBox.ItemsSource = choices;
        InstanceFolderComboBox.SelectedItem = choices.Contains(selected) ? selected : "全部版本";
        FilterInstalledInstances();
        UpdateInstanceFolderIcon();
    }

    private void InstanceFolderComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        FilterInstalledInstances();
        UpdateInstanceFolderIcon();
    }

    private void UpdateInstanceFolderIcon()
    {
        if (InstanceFolderIconImage is null) return;
        var selected = InstanceFolderComboBox?.SelectedItem as string;
        if (string.IsNullOrEmpty(selected) || selected == "全部版本")
        {
            InstanceFolderIconImage.Source = CategoryManagerWindow.DefaultFolderIcon();
            return;
        }
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(selected))).ToLowerInvariant();
        var iconPath = Path.Combine(InstanceFolderIconsDirectory, hash + ".png");
        if (!File.Exists(iconPath))
        {
            InstanceFolderIconImage.Source = CategoryManagerWindow.DefaultFolderIcon();
            return;
        }
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 48;
            image.UriSource = new Uri(iconPath);
            image.EndInit();
            image.Freeze();
            InstanceFolderIconImage.Source = image;
        }
        catch { InstanceFolderIconImage.Source = CategoryManagerWindow.DefaultFolderIcon(); }
    }

    private void FilterInstalledInstances()
    {
        if (InstancesListView is null || InstanceFolderComboBox?.SelectedItem is not string folder) return;
        var selectedId = SelectedInstance?.Id;
        var visible = folder == "全部版本" ? _instances : _instances.Where(profile => profile.VirtualFolder == folder).ToList();
        InstancesListView.ItemsSource = visible;
        InstancesListView.SelectedItem = visible.FirstOrDefault(profile => profile.Id == selectedId);
    }

    private string InstanceFolderIconsDirectory => Path.Combine(ProfileDirectory, "version-folder-icons");

    private void ManageInstanceFoldersButton_Click(object sender, RoutedEventArgs e)
    {
        var folders = LoadInstanceFolders();
        var selectedProfiles = InstancesListView.SelectedItems.Cast<InstanceProfile>().ToList();
        var dialog = new CategoryManagerWindow(folders, _instances, selectedProfiles, InstanceFolderIconsDirectory)
        {
            Owner = this
        };
        dialog.ShowDialog();
        File.WriteAllText(InstanceFoldersPath, System.Text.Json.JsonSerializer.Serialize(folders));
        _catalog.Save(_instances);
        RefreshInstanceFolderChoices();
        InstancesListView.Items.Refresh();
        VersionComboBox.Items.Refresh();
        ModsInstanceComboBox.Items.Refresh();
        InstancesStatusText.Text = "分类与版本归类已保存。";
    }

    private void CreateInstanceFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var name = PromptText("新建虚拟文件夹", "输入分类名称：");
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        var folders = LoadInstanceFolders();
        if (!folders.Contains(name, StringComparer.OrdinalIgnoreCase)) folders.Add(name);
        File.WriteAllText(InstanceFoldersPath, System.Text.Json.JsonSerializer.Serialize(folders));
        RefreshInstanceFolderChoices();
        InstanceFolderComboBox.SelectedItem = name;
        InstancesStatusText.Text = $"已创建分类“{name}”。选择版本后点击“归入分类”即可整理。";
    }

    private void AssignInstanceFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedInstance is not { } profile) { InstancesStatusText.Text = "请先选择一个版本。"; return; }
        if (InstanceFolderComboBox.SelectedItem is not string folder) return;
        profile.VirtualFolder = folder == "全部版本" ? "" : folder;
        _catalog.Save(_instances);
        InstancesListView.Items.Refresh(); VersionComboBox.Items.Refresh(); ModsInstanceComboBox.Items.Refresh();
        FilterInstalledInstances();
        InstancesStatusText.Text = string.IsNullOrEmpty(profile.VirtualFolder)
            ? $"已将 {profile.DisplayName} 移出分类。" : $"已将版本归入“{profile.VirtualFolder}”。";
    }

    private string InstanceIconsDirectory => Path.Combine(ProfileDirectory, "version-icons");

    private string InstanceIconPath(InstanceProfile profile)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(profile.Id))).ToLowerInvariant();
        return Path.Combine(InstanceIconsDirectory, hash + ".png");
    }

    private BitmapSource? LoadInstanceIcon(InstanceProfile profile)
    {
        var path = InstanceIconPath(profile);
        if (!File.Exists(path)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 96;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }

    private void ChooseInstanceIconButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedInstance is not { } profile) { InstancesStatusText.Text = "请先选择一个版本，再设置它的图标。"; return; }
        var dialog = new OpenFileDialog { Title = "选择版本图标", Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp|所有文件|*.*", Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 20L * 1024 * 1024) throw new InvalidDataException("图片文件不能超过 20 MB。");
            using var input = File.OpenRead(dialog.FileName);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames.FirstOrDefault() ?? throw new InvalidDataException("无法读取图片。");
            if (frame.PixelWidth > 4096 || frame.PixelHeight > 4096 || (long)frame.PixelWidth * frame.PixelHeight > 16_777_216)
                throw new InvalidDataException("图片尺寸不能超过 4096×4096 像素。");
            SaveInstanceIcon(frame, InstanceIconPath(profile));
            profile.IconSource = LoadInstanceIcon(profile);
            InstancesListView.Items.Refresh();
            InstancesStatusText.Text = $"已更新“{profile.DisplayName}”的图标。";
        }
        catch (Exception ex) { MessageBox.Show(this, $"无法设置版本图标：{ex.Message}", "版本图标", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private static void SaveInstanceIcon(BitmapSource source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        const int size = 96;
        var scale = Math.Min(size / (double)source.PixelWidth, size / (double)source.PixelHeight);
        var width = Math.Max(1, (int)Math.Round(source.PixelWidth * scale));
        var height = Math.Max(1, (int)Math.Round(source.PixelHeight * scale));
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var image = new TransformedBitmap(source, new ScaleTransform(width / (double)source.PixelWidth, height / (double)source.PixelHeight));
            context.DrawImage(image, new Rect((size - width) / 2d, (size - height) / 2d, width, height));
        }
        var rendered = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rendered));
        using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(output);
    }

    private void RenameInstanceButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedInstance is not { } profile) { InstancesStatusText.Text = "请先选择一个版本。"; return; }
        var name = PromptText("重命名版本", "输入启动器中显示的名称：", profile.CustomName);
        if (name is null) return;
        profile.CustomName = name.Trim();
        _catalog.Save(_instances);
        InstancesListView.Items.Refresh(); VersionComboBox.Items.Refresh(); ModsInstanceComboBox.Items.Refresh();
        InstancesStatusText.Text = $"版本显示名称已更新为“{profile.DisplayName}”。磁盘上的版本文件没有移动或改名。";
    }

    private string? PromptText(string title, string label, string initial = "")
    {
        var window = new Window { Title = title, Owner = this, Width = 390, Height = 170,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 8) });
        var text = new TextBox { Text = initial, Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(text);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "确定", IsDefault = true, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(12, 5, 12, 5) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel); panel.Children.Add(buttons); window.Content = panel;
        ok.Click += (_, _) => window.DialogResult = true;
        return window.ShowDialog() == true ? text.Text : null;
    }

    private void OpenInstanceFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedInstance is not { } profile) { InstancesStatusText.Text = "请先选择一个已安装版本。"; return; }
        var directory = profile.Imported && profile.UsePclFiles
            ? Path.GetDirectoryName(profile.VersionJsonPath)!
            : profile.Imported ? profile.BaseDirectory : profile.GameDirectory;
        Directory.CreateDirectory(directory);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(directory) { UseShellExecute = true });
    }

    private void UninstallSelectedInstanceButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedInstance is not { } profile)
        {
            InstancesStatusText.Text = "请先选择要卸载的版本。";
            return;
        }

        var prompt = profile.Imported
            ? $"从 CIE 移除“{profile.DisplayName}”吗？\n\n只会移除 CIE 的版本记录和导入副本。PCL 原目录、MOD、存档与设置都会保留。"
            : $"卸载“{profile.DisplayName}”吗？\n\n会删除 CIE 为该版本下载的游戏文件和本地数据。此操作无法撤销。";
        if (MessageBox.Show(this, prompt, "确认卸载版本", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            var profiles = _catalog.Load();
            var instancesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CIE", "instances");
            if (profile.Imported)
            {
                DeleteCieOwnedDirectory(profile.GameDirectory, instancesRoot);
            }
            else
            {
                var ownedInstallRoot = string.IsNullOrWhiteSpace(profile.InstallRootDirectory) ? instancesRoot : profile.InstallRootDirectory;
                var remainingProfiles = profiles.Where(p => p.Id != profile.Id && !p.Imported).ToList();
                var sharedRoot = remainingProfiles.Any(p => SamePath(p.BaseDirectory, profile.BaseDirectory));
                if (sharedRoot)
                {
                    var versionDirectory = Path.GetDirectoryName(profile.VersionJsonPath)!;
                    var versionsRoot = Path.Combine(profile.BaseDirectory, "versions");
                    if (!IsPathInside(versionDirectory, versionsRoot))
                        throw new InvalidDataException("版本目录不在 CIE 的游戏文件夹内，已取消卸载以保护其他文件。");
                    if (Directory.Exists(versionDirectory)) Directory.Delete(versionDirectory, true);
                }
                else
                {
                    DeleteCieOwnedDirectory(profile.BaseDirectory, ownedInstallRoot);
                }
            }

            _catalog.Save(profiles.Where(p => p.Id != profile.Id));
            LoadInstances();
            InstancesStatusText.Text = profile.Imported
                ? $"已从 CIE 移除 {profile.DisplayName}；PCL 原文件保留完整。"
                : $"已卸载 {profile.DisplayName}。";
        }
        catch (Exception ex)
        {
            InstancesStatusText.Text = $"卸载失败：{ex.Message}";
        }
    }

    private static void DeleteCieOwnedDirectory(string path, string instancesRoot)
    {
        if (!IsPathInside(path, instancesRoot))
            throw new InvalidDataException("目标文件夹不属于 CIE 的版本目录，已取消卸载以保护原文件。");
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    private static bool IsPathInside(string path, string root)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        // Only allow deleting descendants; the ownership root itself must never be removable.
        return fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SamePath(string first, string second) =>
        Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar)
            .Equals(Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    private async void LaunchSelectedInstanceButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedInstance is not { } profile) { InstancesStatusText.Text = "请先选择一个已安装版本。"; return; }
        await LaunchProfileAsync(profile);
    }

    private async Task LaunchProfileAsync(InstanceProfile profile)
    {
        var session = _littleSkin;
        var playerName = session?.SelectedProfile?.Name ?? _offlineName;
        if (session == null && !Regex.IsMatch(playerName, "^[A-Za-z0-9_]{3,16}$"))
        {
            GameStatusText.Text = "请先在玩家资料页设置有效的离线昵称。";
            return;
        }
        try
        {
            GameStatusText.Text = $"正在启动 {profile.DisplayName}…";
            string? java = null;
            if (!profile.Imported || !profile.UsePclFiles)
            {
                var javaProgress = new Progress<InstallProgress>(state => GameStatusText.Text = state.Message);
                java = await _installer.EnsureJavaRuntimeAsync(profile, javaProgress);
            }
            var maxFps = GameFpsComboBox.SelectedItem is ComboBoxItem option && int.TryParse(option.Tag?.ToString(), out var parsedFps) ? parsedFps : 144;
            await _launchService.LaunchAsync(profile, playerName, java, session,
                new GamePerformanceSettings(maxFps, OptimizePerformanceCheckBox.IsChecked == true));
            profile.LastPlayed = DateTime.Now;
            _catalog.Save(_catalog.Load().Select(p => p.Id == profile.Id ? profile : p));
            LoadInstances();
            GameStatusText.Text = $"已启动 {profile.DisplayName}，玩家 {playerName}";
        }
        catch (Exception ex)
        {
            GameStatusText.Text = "启动失败。";
            try
            {
                var logDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CIE", "logs");
                Directory.CreateDirectory(logDirectory);
                File.WriteAllText(Path.Combine(logDirectory, "last-launch-error.txt"), ex.ToString());
            }
            catch { }
            ShowDiagnosticsPopup(profile, ex);
        }
    }

    private void DownloadsButton_Click(object sender, RoutedEventArgs e) => ShowPlaceholderPage(
        "下载管理", "在这里查看游戏文件下载进度。\n\n下载管理功能正在开发中。");

    private async void LaunchButton_Click(object sender, RoutedEventArgs e)
    {
        if (VersionComboBox.SelectedItem is InstanceProfile profile)
        {
            await LaunchProfileAsync(profile);
        }
        else
        {
            VersionsButton_Click(sender, e);
            if (_versions.Count == 0) await RefreshVersionsAsync();
            InstallStatusText.Text = "这里可以选择要安装的游戏版本。安装后回到主页启动。";
        }
    }

    private void ShowHomePage()
    {
        PageTitle.Text = "主页";
        HomePage.Visibility = Visibility.Visible;
        UpdateSakuraEffect();
        DiagnosticsPage.Visibility = Visibility.Collapsed;
        VersionsPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;
        ModsPage.Visibility = Visibility.Collapsed;
        InstancesPage.Visibility = Visibility.Collapsed;
        PlaceholderPage.Visibility = Visibility.Collapsed;
    }

    private void ShowPlaceholderPage(string title, string description)
    {
        PageTitle.Text = title;
        PlaceholderTitle.Text = title;
        PlaceholderDescription.Text = description;
        HomePage.Visibility = Visibility.Collapsed;
        DiagnosticsPage.Visibility = Visibility.Collapsed;
        VersionsPage.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Collapsed;
        ModsPage.Visibility = Visibility.Collapsed;
        InstancesPage.Visibility = Visibility.Collapsed;
        PlaceholderPage.Visibility = Visibility.Visible;
    }
}

