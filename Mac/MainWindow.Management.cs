using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace CIE;

public partial class MainWindow
{
    private async Task<bool> Dialog(string title, Control content, string accept = "确定")
    {
        var window = new Window { Title = title, Width = 480, SizeToContent = SizeToContent.Height, MaxHeight = 620, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var yes = new Button { Content = accept }; yes.Click += (_, _) => window.Close(true);
        var no = new Button { Content = "取消" }; no.Click += (_, _) => window.Close(false);
        var layout = new StackPanel { Margin = new Thickness(24), Spacing = 14 }; layout.Children.Add(content); layout.Children.Add(Row(yes, no));
        window.Content = layout; return await window.ShowDialog<bool>(this);
    }
    private async Task<string?> Ask(string title, string initial = "")
    {
        var field = new TextBox { Text = initial, MaxLength = 64 };
        return await Dialog(title, field) && !string.IsNullOrWhiteSpace(field.Text) ? field.Text.Trim() : null;
    }
    private readonly LittleSkinSessionStore sessions = new(DataDir);
    private bool rememberSession;

    private void RestoreSession()
    {
        try
        {
            account = sessions.Load();
            rememberSession = account != null;
        }
        catch (Exception ex) { GameStatusText.Text = "无法恢复 LittleSkin 登录，请重新登录。" + ex.Message; }
    }

    private async Task Login()
    {
        if (account != null)
        {
            var old = account;
            sessions.Clear();
            account = null;
            rememberSession = false;
            Show("主页");
            GameStatusText.Text = "已清除本机登录，正在通知 LittleSkin…";
            try
            {
                await LittleSkinService.InvalidateAsync(old);
                GameStatusText.Text = "已退出 LittleSkin。";
            }
            catch (Exception) { GameStatusText.Text = "已清除本机登录。暂时无法连接 LittleSkin 注销远端会话。"; }
            return;
        }

        var window = new Window
        {
            Title = "LittleSkin 登录", Width = 465, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false
        };
        var user = new TextBox { Watermark = "邮箱或角色名" };
        var pass = new TextBox { Watermark = "密码", PasswordChar = '●' };
        var reveal = new CheckBox { Content = "显示密码" };
        reveal.IsCheckedChanged += (_, _) => pass.RevealPassword = reveal.IsChecked == true;
        var remember = new CheckBox { Content = "保持登录", IsChecked = true };
        var roles = new ComboBox { IsVisible = false, DisplayMemberBinding = new Avalonia.Data.Binding("Name") };
        var submit = new Button { Content = "登录", IsDefault = true };
        var cancel = new Button { Content = "取消", IsCancel = true };
        var feedback = Label("");
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 12 };
        panel.Children.Add(Label("LittleSkin 账号"));
        panel.Children.Add(user);
        panel.Children.Add(pass);
        panel.Children.Add(roles);
        panel.Children.Add(Row(reveal, remember));
        panel.Children.Add(Label("保持登录会在本机保存仅当前系统用户可读的会话凭据。退出时清除。密码只用于本次验证。"));
        panel.Children.Add(feedback);
        panel.Children.Add(Row(submit, cancel));
        window.Content = panel;
        using var closed = new CancellationTokenSource();
        var ct = closed.Token;
        window.Closed += (_, _) => { closed.Cancel(); pass.Text = ""; };
        cancel.Click += (_, _) => window.Close();
        LittleSkinLogin? pending = null;
        submit.Click += async (_, _) =>
        {
            if (!submit.IsEnabled) return;
            if (pending == null && (string.IsNullOrWhiteSpace(user.Text) || string.IsNullOrEmpty(pass.Text)))
            {
                feedback.Text = "请输入账号和密码。";
                return;
            }
            submit.IsEnabled = user.IsEnabled = pass.IsEnabled = roles.IsEnabled = false;
            feedback.Text = "正在验证 LittleSkin 账号…";
            try
            {
                if (pending == null)
                {
                    pending = await LittleSkinService.AuthenticateAsync(user.Text!.Trim(), pass.Text!, ct);
                    ct.ThrowIfCancellationRequested();
                    pass.Text = "";
                    if (pending.SelectedProfile == null)
                    {
                        user.IsVisible = pass.IsVisible = reveal.IsVisible = false;
                        roles.ItemsSource = pending.AvailableProfiles;
                        roles.SelectedIndex = 0;
                        roles.IsVisible = true;
                        feedback.Text = "请选择要使用的游戏角色。";
                        submit.Content = "使用此角色";
                        return;
                    }
                }
                else if (roles.SelectedItem is LittleSkinProfile role)
                {
                    pending = await LittleSkinService.SelectProfileAsync(pending, role, ct);
                }
                ct.ThrowIfCancellationRequested();
                if (pending.SelectedProfile != null) window.Close(pending);
            }
            catch (OperationCanceledException) { feedback.Text = "连接超时，请检查网络后重试。"; }
            catch (Exception ex) { feedback.Text = ex.Message; }
            finally
            {
                submit.IsEnabled = user.IsEnabled = pass.IsEnabled = roles.IsEnabled = true;
                if (!ct.IsCancellationRequested && pending == null) pass.Focus();
            }
        };
        var login = await window.ShowDialog<LittleSkinLogin?>(this);
        if (login == null) return;
        account = login;
        rememberSession = remember.IsChecked == true;
        Show("主页");
        try
        {
            if (rememberSession) sessions.Save(login);
            else sessions.Clear();
            GameStatusText.Text = "已登录 LittleSkin · " + login.SelectedProfile!.Name;
        }
        catch (Exception ex)
        {
            rememberSession = false;
            GameStatusText.Text = "已登录，但无法保存会话。" + ex.Message;
        }
    }

    private static string IconFile(string key)
    {
        var dir = Directory.CreateDirectory(Path.Combine(DataDir, "icons")).FullName;
        return Path.Combine(dir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".png");
    }
    private async Task ChooseIcon(string key)
    {
        var files = await Files("选择图片", false, "*.png", "*.jpg", "*.jpeg");
        if (files.Length == 0) return;
        if (new FileInfo(files[0]).Length > 8_000_000) throw new InvalidDataException("请选择 8 MB 以内的图片。");
        using var input = File.OpenRead(files[0]); using var bmp = Bitmap.DecodeToWidth(input, 96);
        if (bmp.PixelSize.Height > 768) throw new InvalidDataException("请选择接近正方形的图标。");
        bmp.Save(IconFile(key));
    }
    private static Control ItemIcon(string key, string fallback)
    {
        var path = IconFile(key);
        if (!File.Exists(path)) return Label(fallback);
        return new Image { Source = new Bitmap(path), Width = 34, Height = 34, Stretch = Stretch.Uniform };
    }
    private void Library()
    {
        var filter = new ComboBox { MinWidth = 170, ItemsSource = new[] { "全部版本" }.Concat(prefs.Folders).ToArray(), SelectedIndex = 0 };
        var list = new ListBox { Height = 290, SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle };
        list.ItemTemplate = new FuncDataTemplate<InstanceProfile>((p, _) => Row(ItemIcon(p.Id, "◇"), Label(p.DisplayName)));
        void Filter() { list.ItemsSource = _instances.Where(p => filter.SelectedIndex <= 0 || p.VirtualFolder == (string?)filter.SelectedItem).ToArray(); }
        filter.SelectionChanged += (_, _) => Filter(); Filter();
        InstanceProfile Pick() => list.SelectedItem as InstanceProfile ?? throw new InvalidOperationException("请先选择一个版本。");
        page.Children.Add(Row(filter, ActionButton("导入已有 .minecraft", async () =>
        {
            var items = await StorageProvider.OpenFolderPickerAsync(new() { Title = "选择含 versions 的 Minecraft 目录" });
            if (items.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            _catalog.ImportMinecraftFolder(path); LoadInstances(); Show(section);
        })));
        page.Children.Add(list); page.Children.Add(Row(ActionButton("切换至主页", () => { instance.SelectedItem = Pick(); Show("主页"); return Task.CompletedTask; }),
            ActionButton("打开目录", () => OpenFolder(DirectoryOf(Pick()))),
            ActionButton("重命名", async () => { var p = Pick(); if (await Ask("版本名称", p.DisplayName) is { } n) { p.CustomName = n; _catalog.Save(_instances); LoadInstances(); Show(section); } }),
            ActionButton("设置图标", async () => { await ChooseIcon(Pick().Id); Show(section); }),
            ActionButton("卸载或移除", async () =>
            {
                var p = Pick();
                if (!await Dialog("确认移除 " + p.DisplayName, Label(p.Imported ? "从 CIE 列表移除导入记录，保留原目录。" : "此操作会删除该实例的模组、存档与游戏文件。"), "确认移除")) return;
                if (!p.Imported)
                {
                    var dir = new DirectoryInfo(Path.GetFullPath(p.BaseDirectory));
                    if (string.IsNullOrEmpty(p.InstallRootDirectory) || dir.Parent?.FullName != Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.InstallRootDirectory)) || !File.Exists(Path.Combine(dir.FullName, "installed.txt")) || dir.LinkTarget != null)
                        throw new InvalidDataException("无法确认目录属于此实例，请手动检查。");
                    dir.Delete(true);
                }
                _catalog.Save(_instances.Where(x => x.Id != p.Id)); LoadInstances(); Show(section);
            })));
        page.Children.Add(ActionButton("分类管理", async () =>
        {
            var selection = list.SelectedItems?.OfType<InstanceProfile>().ToArray() ?? [];
            var folder = new ComboBox { ItemsSource = prefs.Folders.ToArray(), SelectedIndex = prefs.Folders.Count > 0 ? 0 : -1 };
            var op = new ComboBox { ItemsSource = new[] { "归入分类", "移出分类", "新建分类", "重命名分类", "删除分类", "更换分类图标" }, SelectedIndex = 0 };
            if (!await Dialog("分类管理", Row(folder, op))) return;
            var old = folder.SelectedItem as string;
            if (op.SelectedIndex is 0 or 1 && selection.Length == 0) throw new InvalidOperationException("先在版本列表勾选要归类的版本。");
            if (op.SelectedIndex is 2 or 3)
            {
                if (op.SelectedIndex == 3 && old == null) return;
                if (await Ask("分类名称", op.SelectedIndex == 3 ? old ?? "" : "") is not { } n) return;
                if (n == "全部版本" || prefs.Folders.Contains(n)) throw new InvalidDataException("分类名称已存在。");
                prefs.Folders.Add(n);
                if (op.SelectedIndex == 3)
                {
                    prefs.Folders.Remove(old!); foreach (var p in _instances.Where(p => p.VirtualFolder == old)) p.VirtualFolder = n;
                    if (File.Exists(IconFile("folder:" + old))) File.Move(IconFile("folder:" + old), IconFile("folder:" + n), true);
                }
            }
            else if (op.SelectedIndex == 1) { foreach (var p in selection) p.VirtualFolder = ""; }
            else if (old != null)
            {
                if (op.SelectedIndex == 0) foreach (var p in selection) p.VirtualFolder = old;
                if (op.SelectedIndex == 4) { prefs.Folders.Remove(old); foreach (var p in _instances.Where(p => p.VirtualFolder == old)) p.VirtualFolder = ""; }
                if (op.SelectedIndex == 5) await ChooseIcon("folder:" + old);
            }
            Save(); _catalog.Save(_instances); LoadInstances(); Show(section);
        }));
        filter.ItemTemplate = new FuncDataTemplate<string>((s, _) => Row(ItemIcon("folder:" + s, "📁"), Label(s)));
    }

    private async Task AddJars(string[] paths)
    {
        string mods = Directory.CreateDirectory(GetModsDirectory()).FullName;
        foreach (var file in paths.Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)))
        {
            using var zip = ZipFile.OpenRead(file); _ = zip.Entries.Count;
            File.Copy(file, Path.Combine(mods, Path.GetFileName(file)), false);
        }
        Show("模组管理");
    }

    private void Mods()
    {
        page.Children.Add(Row(Label("管理版本"), instance, ActionButton("刷新列表", () => { Show(section); return Task.CompletedTask; })));
        if (instance.SelectedItem is not InstanceProfile p) return;
        var local = new ListBox { Height = 195 };
        void Scan()
        {
            var mods = Directory.EnumerateFiles(Directory.CreateDirectory(GetModsDirectory()).FullName)
                .Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
                .Select(f => InspectMod(f, Selected.GameVersion)).ToList();
            CheckModDependenciesAndOrder(mods); local.ItemsSource = mods;
        }
        if (p.Imported)
        {
            var source = new CheckBox { Content = "使用导入版本目录中的模组与存档", IsChecked = p.UsePclFiles };
            source.IsCheckedChanged += (_, _) => { p.UsePclFiles = source.IsChecked == true; _catalog.Save(_instances); Scan(); }; page.Children.Add(source);
        }
        local.ItemTemplate = new FuncDataTemplate<ModEntry>((m, _) => Row(ModArtwork.Tile(m.Path, true), Label($"{m.EnabledLabel}　{m.Name}\n{m.Compatibility} · {m.DependencyStatus} · {m.LoadOrderStatus}")));
        Scan(); page.Children.Add(local);
        page.Children.Add(Row(ActionButton("启用 / 停用", () => { if (local.SelectedItem is ModEntry m) File.Move(m.Path, m.Enabled ? m.Path + ".disabled" : m.Path[..^9]); Scan(); return Task.CompletedTask; }),
            ActionButton("添加 .jar", async () => await AddJars(await Files("添加模组", true, "*.jar"))), ActionButton("打开模组目录", () => OpenFolder(GetModsDirectory()))));
        page.Children.Add(ActionButton("检查所选模组更新", async () =>
        {
            if (local.SelectedItem is not ModEntry mod) throw new InvalidOperationException("请先选择已安装的模组。");
            await using var file = File.OpenRead(mod.Path);
            var hash = Convert.ToHexString(await SHA1.HashDataAsync(file)).ToLowerInvariant();
            var loader = GetModrinthLoader(Selected);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"https://api.modrinth.com/v2/version_file/{hash}/update?algorithm=sha1");
            request.Headers.UserAgent.ParseAdd("CIE-Launcher/1.1");
            request.Content = System.Net.Http.Json.JsonContent.Create(new { loaders = new[] { loader }, game_versions = new[] { Selected.GameVersion } });
            using var reply = await ModrinthClient.SendAsync(request);
            if (reply.StatusCode == System.Net.HttpStatusCode.NotFound) { GameStatusText.Text="Modrinth 未收录此文件或没有兼容更新。"; return; }
            reply.EnsureSuccessStatusCode();
            var version = await System.Text.Json.JsonSerializer.DeserializeAsync<ModrinthVersionInfo>(await reply.Content.ReadAsStreamAsync(), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (version is null) throw new InvalidDataException("无法读取模组版本信息。");
            GameStatusText.Text = version.Files.Any(f => string.Equals(f.Hashes?.Sha1,hash,StringComparison.OrdinalIgnoreCase))
                ? "当前文件已是适配版本。" : $"有可用更新：{version.VersionNumber}。可在搜索页查看。";
        }));
        page.Children.Add(Label("可将 .jar 文件直接拖入此页安装。"));
        var query = new TextBox { Watermark = "模组名称，例如 投影", Width = 240 }; var hits = new ListBox { Height = 240 };
        hits.ItemTemplate = new FuncDataTemplate<ModrinthProjectHit>((h, _) => Row(ModArtwork.Tile(h.IconUrl ?? "", false), Label($"{h.Title}　↓ {h.Downloads}\n{h.Description}")));
        async Task Search()
        {
            var target = Selected; var term = query.Text?.Trim() ?? ""; var facets = BuildModrinthFacets(target);
            List<ModrinthProjectHit> result = [];
            if (ContainsChinese(term))
            {
                try { result = await BuildChineseModResultsAsync(await SearchMcmodEntriesAsync(term), facets); } catch (HttpRequestException) { }
            }
            if (result.Count == 0)
                foreach (var keyword in GetModrinthSearchTerms(term))
                    result.AddRange(await SearchModrinthProjectsAsync(keyword, facets, term.Length == 0 ? "downloads" : "relevance"));
            if (Selected.Id == target.Id) hits.ItemsSource = result.DistinctBy(h => h.ProjectId.Length == 0 ? h.Title : h.ProjectId).ToArray();
        }
        page.Children.Add(Row(query, ActionButton("搜索 / 下载榜", Search))); page.Children.Add(hits);
        page.Children.Add(Row(ActionButton("安装所选模组", async () =>
        {
            if (hits.SelectedItem is not ModrinthProjectHit h || string.IsNullOrEmpty(h.ProjectId)) return;
            var target = Selected;
            var version = (await GetModrinthVersionsAsync(h.ProjectId, target)).FirstOrDefault() ?? throw new InvalidOperationException("没有兼容版本。");
            var deps = await ResolveDependencyNamesAsync(version.Dependencies);
            if (!await Dialog("安装 " + h.Title, Label(deps.Count == 0 ? "安装到 " + target.DisplayName : "同时安装必需前置：" + string.Join("、", deps)))) return;
            await InstallModrinthDependencyTreeAsync(version, target, new()); Scan();
        }), ActionButton("查看百科", async () => { if (hits.SelectedItem is ModrinthProjectHit h) { var url = h.WikiUrl ?? (await FindMcmodEntryAsync(h))?.WikiUrl; if (url != null) await Visit(url); else GameStatusText.Text = "未找到对应百科。"; } })));
        _ = Recommendations();
        async Task Recommendations() { try { await Search(); } catch (Exception ex) { if (section == "模组管理") GameStatusText.Text = ex.Message; } }
    }
}
