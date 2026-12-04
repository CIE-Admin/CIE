using System.Diagnostics;
using System.IO;
using System.Windows;

namespace CIE;

public partial class MainWindow
{
    private string _latestReleaseId = "";
    private LittleSkinLogin? _littleSkin;
    private async void AccountMode_Click(object sender, RoutedEventArgs e)
    {
        AccountModeButton.IsEnabled = false;
        try
        {
            if (_littleSkin != null)
            {
                var previous = _littleSkin;
                _littleSkin = null;
                OfflineControls.Visibility = Visibility.Visible;
                AccountStatus.Text = "当前使用离线昵称";
                AccountModeButton.Content = "LittleSkin 登录";
                await LittleSkinService.InvalidateAsync(previous);
            }
            else
            {
                var window = new LittleSkinWindow { Owner = this };
                if (window.ShowDialog() != true || window.Session?.SelectedProfile is not {} role) return;
                _littleSkin = window.Session;
                AccountStatus.Text = $"LittleSkin · {role.Name}";
                AccountModeButton.Content = "退出 LittleSkin";
                OfflineControls.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex) { GameStatusText.Text = ex.Message; }
        finally { AccountModeButton.IsEnabled = true; }
    }
    private int _lastGreeting = -1;
    private static readonly string[] Greetings =
    [
        "今天想走多远都可以，家里的火把会一直亮着。",
        "小幽灵给你留了一个秋千位。忙累了，就来坐一会儿。",
        "一块方块也是进度。你今天搭起的那一角，明天还在。",
        "愿你挖到第一颗钻石时，刚好有人可以分享那份开心。",
        "谢谢你来看我。祝你今天遇见一片刚好盛开的樱花林！"
    ];

    private void GhostGreeting_Click(object sender, RoutedEventArgs e)
    {
        int index = Random.Shared.Next(Greetings.Length - (_lastGreeting < 0 ? 0 : 1));
        if (_lastGreeting >= 0 && index >= _lastGreeting) index++;
        _lastGreeting = index;
        GhostGreetingText.Text = Greetings[index];
        GhostGreetingPopup.IsOpen = true;
    }

    private void OpenSelectedSaves_Click(object sender, RoutedEventArgs e)
    {
        if (VersionComboBox.SelectedItem is not InstanceProfile profile) return;
        try
        {
            var path = Path.Combine(GameLaunchService.GetLaunchDirectory(profile), "saves");
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { GameStatusText.Text = $"无法打开存档目录：{ex.Message}"; }
    }

    private void InstallLatestRelease_Click(object sender, RoutedEventArgs e)
    {
        if (_isInstalling) return;
        var latest = _versions.Find(v => v.Id == _latestReleaseId && v.Type == "release");
        if (latest is null)
        {
            InstallStatusText.Text = "尚未取得最新正式版，请刷新版本后重试。";
            return;
        }
        var installed = _instances.Find(p => !p.Imported && p.Loader == "原版" && p.GameVersion == latest.Id
            && SamePath(p.BaseDirectory, Path.Combine(_installRoot, latest.Id)));
        if (installed != null)
        {
            VersionComboBox.SelectedItem = installed;
            ShowHomePage();
            GameStatusText.Text = $"已选中本机的 Minecraft {latest.Id}，可以启动了。";
            return;
        }
        VersionCategoryComboBox.SelectedIndex = 0;
        VersionsListView.SelectedItem = latest;
        VersionsListView.ScrollIntoView(latest);
        InstallLoaderComboBox.SelectedIndex = 0;
        InstallVersionButton_Click(sender, e);
    }
}
