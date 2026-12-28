using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace CIE;

public partial class MainWindow : Window
{
    private static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CIE");
    private static readonly string ConfigPath = Path.Combine(DataDir, OperatingSystem.IsLinux() ? "linux-settings.json" : "mac-settings.json");
    private readonly InstanceCatalog _catalog = new();
    private readonly MinecraftInstaller _installer = new();
    private readonly GameLaunchService _game = new();
    private List<MinecraftVersion> _versions = [];
    private List<InstanceProfile> _instances = [];
    private readonly MacSettings prefs;
    private string _installRoot => prefs.InstallRoot;
    private LittleSkinLogin? account;
    private readonly ComboBox instance = new() { MinWidth = 260 };
    private readonly TextBox nickname = new() { Width = 180, Watermark = "离线昵称" };
    private readonly TextBlock GameStatusText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel body = new() { Spacing = 14, Margin = new Thickness(30, 24) };
    private readonly StackPanel nav = new() { Spacing = 10, Margin = new Thickness(14, 24) };
    private readonly Border rail = new();
    private readonly TextBlock heading = new() { FontSize = 29, FontWeight = FontWeight.Bold };
    private readonly StackPanel page = new() { Spacing = 14 };
    private bool busy;
    private string section = "主页";
    private string latest = "";
    private InstanceProfile Selected => instance.SelectedItem as InstanceProfile ?? throw new InvalidOperationException("请先选择一个已安装版本。");
    private static string DirectoryOf(InstanceProfile p) => GameLaunchService.GetLaunchDirectory(p);
    private static string GetModsDirectory(InstanceProfile p) => Path.Combine(DirectoryOf(p), "mods");
    private string GetModsDirectory() => GetModsDirectory(Selected);

    public MainWindow()
    {
        Directory.CreateDirectory(DataDir);
        try { prefs = File.Exists(ConfigPath) ? JsonSerializer.Deserialize<MacSettings>(File.ReadAllText(ConfigPath)) ?? new() : new(); }
        catch (Exception e) { DiagnosticLogger.WriteError("读取设置", e.Message); prefs = new(); }
        Title = "CIE Launcher"; Width = 1080; Height = 740; MinWidth = 780; MinHeight = 540;
        nickname.Text = prefs.Player; DownloadSource.Mode = prefs.Source;
        var layout = new DockPanel();
        rail.Width = 184; rail.Child = nav; DockPanel.SetDock(rail, Dock.Left); layout.Children.Add(rail);
        var brand = ActionButton("◉   CIE Launcher", () => { SetTheme(prefs.Theme == "蓝白" ? "黑白" : "蓝白"); Show(section); return Task.CompletedTask; });
        brandImage = new Image { Width = 38, Height = 38 }; brand.Content = Row(brandImage, Label("CIE Launcher")); nav.Children.Add(brand);
        foreach (var name in new[] { "主页", "版本管理", "已安装版本", "模组管理", "皮肤衣柜", "设置", "故障排查" })
            nav.Children.Add(ActionButton(name, () => { Show(name); return Task.CompletedTask; }));
        nav.Children.Add(Label("Version " + LauncherUpdateService.CurrentVersion.ToString(3)));
        var panel = new DockPanel();
        var status = new StackPanel { Spacing = 6 };
        cancelPreparation.Click += (_, _) => preparation?.Cancel();
        status.Children.Add(cancelPreparation);
        status.Children.Add(GameStatusText);
        status.Children.Add(launchStatus);
        var banner = new Border { Child = status, Padding = new Thickness(24, 12), MaxHeight = 155 };
        DockPanel.SetDock(banner, Dock.Bottom); panel.Children.Add(banner);
        body.Children.Add(heading); body.Children.Add(page);
        panel.Children.Add(new ScrollViewer { Content = body }); layout.Children.Add(panel); Content = layout;
        instance.SelectionChanged += (_, _) => { if (instance.SelectedItem is InstanceProfile p) { prefs.Selected = p.Id; Save(); if (section == "模组管理") Dispatcher.UIThread.Post(() => { if (section == "模组管理") Show(section); }); } };
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => { e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; });
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray() ?? [];
            await Run(async () => { if (section == "模组管理") await AddJars(paths); else if (paths.FirstOrDefault(IsPack) is { } pack) await InstallModrinthPackAsync(pack); });
        });
        LoadInstances(); SetTheme(prefs.Theme);
        if (!Environment.GetCommandLineArgs().Contains("--check-ui")) RestoreSession();
        var sessionWarning = GameStatusText.Text;
        Show("主页");
        GameStatusText.Text = sessionWarning;
        Opened += async (_, _) =>
        {
            if (OperatingSystem.IsLinux())
            {
                try
                {
                    if (!LinuxLauncher.ConfirmWindowOpened())
                    {
                        GameStatusText.Text = "更新未完成，已恢复原版本。请检查磁盘空间和启动器目录的写入权限。";
                        DiagnosticLogger.WriteError("Linux 更新", GameStatusText.Text);
                        return; // Do not immediately offer the same failed update again.
                    }
                }
                catch (IOException ex) { DiagnosticLogger.WriteError("Linux 更新确认", ex.Message); }
                catch (UnauthorizedAccessException ex) { DiagnosticLogger.WriteError("Linux 更新确认", ex.Message); }
            }
            if (Environment.GetCommandLineArgs().Contains("--check-ui"))
            {
                try
                {
                    await Task.Delay(250); // Allow the native event loop to start before closing the test window.
                    foreach (var name in new[] { "主页", "已安装版本", "模组管理", "皮肤衣柜", "设置", "故障排查", "版本管理" })
                    { Show(name); if (page.Children.Count == 0) throw new InvalidOperationException(name); }
                    Close();
                }
                catch (Exception error) { Console.Error.WriteLine(error); Environment.Exit(1); }
                return;
            }
            try { await CheckUpdates(false); } catch (Exception ex) { DiagnosticLogger.WriteError("版本检查", ex.Message); }
        };
    }

    private void Save()
    {
        var temp = ConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(prefs)); File.Move(temp, ConfigPath, true);
    }

    private void LoadInstances()
    {
        string active = prefs.Selected;
        _instances = _catalog.Load(); instance.ItemsSource = _instances;
        instance.SelectedItem = _instances.FirstOrDefault(p => p.Id == active) ?? _instances.FirstOrDefault();
    }
    private void Show(string name)
    {
        section = name; heading.Text = name; page.Children.Clear(); GameStatusText.Text = "";
        // Detach reusable selectors before moving them to another page.
        if (instance.Parent is Panel old) old.Children.Remove(instance);
        if (nickname.Parent is Panel previous) previous.Children.Remove(nickname);
        switch (name)
        {
            case "主页": Home(); break;
            case "版本管理": Versions(); break;
            case "已安装版本": Library(); break;
            case "模组管理": Mods(); break;
            case "皮肤衣柜": Wardrobe(); break;
            case "设置": Settings(); break;
            default: Diagnostics(); break;
        }
    }

    private void Home()
    {
        if (prefs.Skin.Length > 0 && account == null) page.Children.Add(new Image { Source = Face(Path.Combine(WardrobeDir, Path.GetFileName(prefs.Skin))), Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Left });
        page.Children.Add(Label("游戏版本"));
        page.Children.Add(Row(instance, ActionButton("打开存档", () => OpenFolder(Path.Combine(DirectoryOf(Selected), "saves")))));
        page.Children.Add(Label(account?.SelectedProfile is { } p ? "LittleSkin · " + p.Name : "离线玩家"));
        if (account is null)
        {
            var history = new ComboBox { ItemsSource = prefs.Names, PlaceholderText = "历史昵称", MinWidth = 110 };
            history.SelectionChanged += (_, _) => { if (history.SelectedItem is string name) nickname.Text = name; };
            page.Children.Add(Row(nickname, history, ActionButton("删除历史昵称", () => { if (history.SelectedItem is string name) prefs.Names.Remove(name); Save(); Show("主页"); return Task.CompletedTask; })));
        }
        launchButton = ActionButton("▶  启动游戏", Launch);
        launchButton.IsEnabled = !startingGame;
        page.Children.Add(Row(launchButton, ActionButton(account is null ? "LittleSkin 登录" : "退出 LittleSkin", Login)));
        page.Children.Add(ActionButton("导入整合包", PickPack));
        page.Children.Add(Label("可将 .mrpack 或整合包 .zip 拖入此页。"));
        if (prefs.Theme == "紫罗兰") AddPetals();
    }

    private async Task Launch()
    {
        if (instance.SelectedItem is not InstanceProfile p) { Show("版本管理"); return; }
        var name = account?.SelectedProfile?.Name ?? nickname.Text?.Trim() ?? prefs.Player;
        if (account is null)
        {
            if (!Regex.IsMatch(name, "^[A-Za-z0-9_]{3,16}$")) throw new InvalidDataException("离线昵称须为 3–16 个英文字母、数字或下划线。");
            prefs.Player = name; prefs.Names.Remove(name); prefs.Names.Insert(0, name); Save();
        }
        await StartAndTrackGame(p, name);
    }

    private async Task RefreshVersionsAsync()
    {
        var manifest = await new MinecraftVersionService().GetManifestAsync();
        _versions = manifest.Versions; latest = manifest.Latest.Release;
    }

    private void Versions()
    {
        var kind = new ComboBox { ItemsSource = new[] { "正式版", "快照版", "节日与历史版本" }, SelectedIndex = 0 };
        var version = new ComboBox { MinWidth = 210, MaxDropDownHeight = 340 };
        var loader = new ComboBox { ItemsSource = new[] { "原版", "Fabric", "Forge" }, SelectedIndex = 0 };
        void Filter()
        {
            bool special(string id) => new[] { "3d shareware", "infinite", "oneblock", "20w14∞", "23w13a_or_b", "24w14potato", "25w14craftmine", "15w14a", "2.0" }.Any(s => id.Contains(s, StringComparison.OrdinalIgnoreCase));
            var ids = _versions.Where(v => kind.SelectedIndex switch { 0 => v.Type == "release" && !special(v.Id), 1 => v.Type == "snapshot" && !special(v.Id), _ => special(v.Id) || v.Type.StartsWith("old_") }).Select(v => v.Id).ToArray();
            version.ItemsSource = ids; version.SelectedItem = ids.Contains(latest) ? latest : ids.FirstOrDefault();
        }
        kind.SelectionChanged += (_, _) => Filter(); Filter();
        page.Children.Add(Row(kind, version, ActionButton("刷新版本", async () => { await RefreshVersionsAsync(); Filter(); })));
        page.Children.Add(Row(Label("安装方式"), loader));
        async Task Install(string id, string method)
        {
            var v = _versions.First(x => x.Id == id);
            var key = method == "原版" ? id : id + "-" + method;
            using var cancel = new CancellationTokenSource();
            preparation = cancel;
            string runtime;
            try
            {
                var progress = new Progress<InstallProgress>(state =>
                {
                    if (preparation != cancel) return;
                    GameStatusText.Text = state.Message;
                    cancelPreparation.IsVisible = state.Message.Contains("Java") && state.Percent < 99;
                });
                runtime = await _installer.InstallAsync(id, v.Url, progress, method, key, installRoot: _installRoot, cancellationToken: cancel.Token);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                GameStatusText.Text = "已取消 Java 下载。重试时会复用已校验的文件。";
                return;
            }
            finally { preparation = null; cancelPreparation.IsVisible = false; }
            var p = _catalog.RegisterLocal(id, method, runtime, key, _installRoot); prefs.Selected = p.Id; Save(); LoadInstances(); Show("主页");
            GameStatusText.Text = "已安装 " + p.DisplayName;
        }
        page.Children.Add(Row(ActionButton("安装所选版本", () => Install(version.SelectedItem as string ?? throw new InvalidOperationException("请刷新并选择版本。"), (string)loader.SelectedItem!)),
            ActionButton("一键安装最新原版", async () => { if (_versions.Count == 0) await RefreshVersionsAsync(); var existing = _instances.Find(p => !p.Imported && p.GameVersion == latest && p.Loader == "原版" && p.BaseDirectory == Path.Combine(_installRoot, latest)); if (existing != null) { instance.SelectedItem = existing; Show("主页"); } else await Install(latest, "原版"); }), ActionButton("导入整合包", PickPack)));
        page.Children.Add(Label("安装位置  " + _installRoot)); page.Children.Add(ActionButton("选择安装位置", ChooseRoot));
        if (_versions.Count == 0 && !Environment.GetCommandLineArgs().Contains("--check-ui")) _ = LoadInitial();
        async Task LoadInitial()
        {
            try { await RefreshVersionsAsync(); Filter(); }
            catch (Exception ex) { if (section == "版本管理") ShowDiagnosticsPopup(null, ex); }
        }
    }

    private async Task ChooseRoot()
    {
        var dir = await StorageProvider.OpenFolderPickerAsync(new() { Title = "选择游戏安装位置" });
        if (dir.FirstOrDefault()?.TryGetLocalPath() is { } root) { prefs.InstallRoot = root; Save(); Show(section); }
    }
    private static bool IsPack(string p) => p.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
    private async Task PickPack()
    {
        var files = await Files("选择整合包", false, "*.mrpack", "*.zip");
        if (files.FirstOrDefault() is { } file) await InstallModrinthPackAsync(file);
    }
    private async Task<string[]> Files(string title, bool multi, params string[] patterns) => (await StorageProvider.OpenFilePickerAsync(new() { Title = title, AllowMultiple = multi, FileTypeFilter = [new(title) { Patterns = patterns }] })).Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
    private Progress<InstallProgress> Progress() => new(p => GameStatusText.Text = p.Message);
    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private static WrapPanel Row(params Control[] controls)
    {
        var row = new WrapPanel();
        foreach (var c in controls) { c.Margin = new Thickness(0, 0, 8, 7); row.Children.Add(c); }
        return row;
    }
    private Button ActionButton(string label, Func<Task> task)
    {
        var b = new Button { Content = label, CornerRadius = new CornerRadius(9), Padding = new Thickness(14, 8) };
        b.Click += async (_, _) => await Run(task); return b;
    }
    private async Task Run(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        try { await action(); }
        catch (Exception ex) { ShowDiagnosticsPopup(null, ex); }
        finally { busy = false; }
    }
    private void ShowDiagnosticsPopup(InstanceProfile? profile, Exception e)
    {
        var path = DiagnosticLogger.WriteError(section, e.ToString());
        GameStatusText.Text = e.Message + (path.Length == 0 ? "" : "　日志：" + path);
    }
    private static Task OpenFolder(string path)
    {
        Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); return Task.CompletedTask;
    }
    private static Task Visit(string link)
    {
        if (Uri.TryCreate(link, UriKind.Absolute, out var u) && u.Scheme == "https")
            Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
        return Task.CompletedTask;
    }
}
internal sealed class MacSettings
{
    public string InstallRoot { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CIE", "instances");
    public string Selected { get; set; } = "";
    public string Player { get; set; } = "Player";
    public List<string> Names { get; set; } = [];
    public List<string> Folders { get; set; } = [];
    public string Theme { get; set; } = "黑白";
    public string Source { get; set; } = "official";
    public int Fps { get; set; } = 144;
    public bool Optimize { get; set; }
    public string Skin { get; set; } = "";
}
