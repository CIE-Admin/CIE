using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace CIE;

public partial class MainWindow
{
    private static readonly string WardrobeDir = Path.Combine(DataDir, "skins");
    private Image? brandImage;
    private void SetTheme(string name)
    {
        prefs.Theme = name; bool violet = name == "紫罗兰", blue = name == "蓝白";
        rail.Background = Brush.Parse(violet ? "#EBDFF1" : blue ? "#DCEFFC" : "#EBEBEB");
        Background = Brush.Parse(violet ? "#FAF6FC" : blue ? "#F5FAFE" : "#FFFFFF");
        if (brandImage != null) { using var icon = AssetLoader.Open(new Uri(blue ? "avares://CIE.Mac/Assets/Blue.png" : "avares://CIE.Mac/Assets/CIE.png")); brandImage.Source = new Bitmap(icon); }
        Save();
    }
    private void Wardrobe()
    {
        Directory.CreateDirectory(WardrobeDir);
        var skins = new ListBox { Height = 180, ItemsSource = Directory.GetFiles(WardrobeDir, "*.png").Select(Path.GetFileName).ToArray(), SelectedItem = prefs.Skin };
        var preview = new Image { Width = 112, Height = 112, HorizontalAlignment = HorizontalAlignment.Left };
        void Update() { preview.Source = skins.SelectedItem is string name ? Face(Path.Combine(WardrobeDir, name)) : null; }
        skins.SelectionChanged += (_, _) => Update(); Update(); page.Children.Add(preview); page.Children.Add(skins);
        page.Children.Add(Row(ActionButton("添加皮肤", async () =>
        {
            foreach (var file in await Files("Minecraft 皮肤", true, "*.png"))
            {
                if (new FileInfo(file).Length > 2_000_000) throw new InvalidDataException("皮肤图片过大。");
                using var image = new Bitmap(file); if (image.PixelSize.Width != 64 || image.PixelSize.Height is not (32 or 64)) throw new InvalidDataException("请选择 64×64 或 64×32 PNG 皮肤。");
                var name = Path.GetFileName(file); File.Copy(file, Path.Combine(WardrobeDir, name), false); prefs.Skin = name;
            }
            Save(); Show(section);
        }), ActionButton("用作离线头像", () => { prefs.Skin = skins.SelectedItem as string ?? ""; Save(); Show("主页"); return Task.CompletedTask; }),
        ActionButton("删除皮肤", async () => { if (skins.SelectedItem is string name && await Dialog("删除皮肤", Label(name), "删除")) { File.Delete(Path.Combine(WardrobeDir, name)); if (prefs.Skin == name) prefs.Skin = ""; Save(); Show(section); } })));
    }
    private static IImage? Face(string path)
    {
        if (!File.Exists(path)) return null;
        var bitmap = new Bitmap(path); return new CroppedBitmap(bitmap, new PixelRect(8, 8, 8, 8));
    }

    private void Settings()
    {
        page.Children.Add(Row(Label("主题"), ActionButton("黑白", () => Theme("黑白")), ActionButton("蓝白", () => Theme("蓝白")), ActionButton("🪦🌸", () => Theme("紫罗兰"))));
        if (prefs.Theme == "紫罗兰")
        {
            var ghost = ActionButton("🌸　👻", async () => { string[] messages = ["谢谢你来看我。祝你今天遇见一片樱花林！", "坐一会儿吧，家里的火把一直亮着。", "今天放下的第一块方块，也是新的开始。"]; await Dialog("樱花树下", Label(messages[Random.Shared.Next(messages.Length)]), "收下问候"); });
            ghost.Content = new GhostSwing(); ToolTip.SetTip(ghost,"听小幽灵的问候");
            page.Children.Add(Row(Label("绫于此长眠"), ghost));
        }
        var source = new ComboBox { ItemsSource = new[] { "官方源", "BMCLAPI（中国内地推荐）" }, SelectedIndex = prefs.Source == "bmclapi" ? 1 : 0 };
        source.SelectionChanged += (_, _) => { DownloadSource.Mode = prefs.Source = source.SelectedIndex == 1 ? "bmclapi" : "official"; Save(); };
        var fps = new NumericUpDown { Minimum = 10, Maximum = 1000, Value = prefs.Fps, Increment = 10, Width = 112 };
        var fast = new CheckBox { Content = "优化游戏画质设置以提高帧率", IsChecked = prefs.Optimize };
        fps.ValueChanged += (_, _) => { if (fps.Value is decimal n) { prefs.Fps = (int)n; Save(); } };
        fast.IsCheckedChanged += (_, _) => { prefs.Optimize = fast.IsChecked == true; Save(); };
        page.Children.Add(Row(Label("下载源"), source)); page.Children.Add(Row(Label("帧率上限"), fps, fast));
        page.Children.Add(Row(ActionButton("检查启动器更新", () => CheckUpdates(true)), ActionButton("历史更新日志", async () =>
        {
            var notes = await LauncherUpdateService.GetReleaseHistoryAsync(); await ReadText("更新历史", string.Join("\n\n", notes.Select(n => n.Version + "　" + n.PublishedLabel + "\n" + n.Notes)));
        }), ActionButton("安全声明", async () =>
        {
            using var input = typeof(MainWindow).Assembly.GetManifestResourceStream("CIE.Declaration.xaml")!;
            var doc = XDocument.Load(input); var text = doc.Descendants().First(e => e.Name.LocalName == "TextBlock" && e.Descendants().Any(x => x.Name.LocalName == "Run"));
            await ReadText("CIE 安全声明", string.Concat(text.Nodes().Select(n => n is XText t ? t.Value : n is XElement e ? e.Name.LocalName == "LineBreak" ? "\n" : e.Attribute("Text")?.Value : "")));
        })));
        page.Children.Add(Row(ActionButton("CIE Wiki", () => Visit("https://wiki.server-federation.top/zh/CIE集团CIE社团历史")), Label("反馈 QQ 群　928579066")));
        page.Children.Add(ActionButton("卸载 CIE Launcher", UninstallApp));
        Task Theme(string name) { SetTheme(name); Show("设置"); return Task.CompletedTask; }
    }

    private async Task ReadText(string title, string text) => await Dialog(title, new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 350, AcceptsReturn = true });
    private void Diagnostics()
    {
        page.Children.Add(Label(DiagnosticLogger.LogDirectory));
        page.Children.Add(Row(ActionButton("打开日志目录", () => OpenFolder(DiagnosticLogger.LogDirectory)), ActionButton("最近错误", async () =>
        {
            var file = Path.Combine(DiagnosticLogger.LogDirectory, "last-error.txt");
            await ReadText("最近错误", File.Exists(file) ? await File.ReadAllTextAsync(file) : "尚无错误记录。");
        }), ActionButton("游戏日志", () => OpenFolder(Path.Combine(DirectoryOf(Selected), "logs")))));
    }

    private async Task CheckUpdates(bool manual)
    {
        var update = await LauncherUpdateService.CheckAsync();
        if (update == null) { if (manual) GameStatusText.Text = "已是最新版本。"; return; }
        if (!await Dialog("发现 CIE " + update.Version, new ScrollViewer { MaxHeight = 340, Content = Label(update.ReleaseNotes) }, "更新并重启")) return;
        var (zip, _) = await LauncherUpdateService.DownloadAndVerifyAsync(update);
        if (OperatingSystem.IsLinux())
        {
            try
            {
                GameStatusText.Text = "更新包校验通过，正在准备重启…";
                await LinuxLauncher.InstallUpdateAsync(zip);
                Close();
            }
            finally
            {
                try { File.Delete(zip); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { DiagnosticLogger.WriteError("清理更新包", ex.Message); }
            }
            return;
        }
        var folder = Directory.CreateDirectory(Path.Combine(DataDir, "updates", "mac-" + Guid.NewGuid().ToString("N"))).FullName;
        var info = new ProcessStartInfo("/usr/bin/ditto") { UseShellExecute = false };
        foreach (var a in new[] { "-x", "-k", zip, folder }) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!; await process.WaitForExitAsync();
        if (process.ExitCode != 0 || !Directory.Exists(Path.Combine(folder, "CIE Launcher.app"))) throw new InvalidDataException("Mac 更新包解压失败。");
        if (await MacBundleUpdate.RestartWithUpdateAsync(Path.Combine(folder, "CIE Launcher.app"))) { Close(); return; }
        await OpenFolder(folder); GameStatusText.Text = "更新已校验并解压。请退出 CIE，将新应用拖入「应用程序」并点「替换」。";
    }

    private void AddPetals()
    {
        var canvas = new Canvas { Height = 90, ClipToBounds = true, IsHitTestVisible = false };
        var petals = Enumerable.Range(0, 24).Select(_ => (shape: new Ellipse { Width = 7, Height = 4, Fill = Brush.Parse("#E5A8C4") }, phase: Random.Shared.NextDouble() * 12)).ToArray();
        foreach (var p in petals) canvas.Children.Add(p.shape);
        var watch = Stopwatch.StartNew(); var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            for (int i = 0; i < petals.Length; i++)
            {
                var p = petals[i]; double t = (watch.Elapsed.TotalSeconds + p.phase) % 12;
                Canvas.SetTop(p.shape, Math.Min(t / 9, 1) * 84); Canvas.SetLeft(p.shape, (i + .5) * canvas.Bounds.Width / 24 + Math.Sin(t + i) * 10);
            }
        };
        canvas.AttachedToVisualTree += (_, _) => timer.Start(); canvas.DetachedFromVisualTree += (_, _) => timer.Stop(); page.Children.Add(canvas);
    }
}
