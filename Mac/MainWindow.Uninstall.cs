using System.Diagnostics;
using Avalonia.Controls;

namespace CIE;

public partial class MainWindow
{
    private async Task UninstallApp()
    {
        var bundle = Environment.ProcessPath == null ? null : Directory.GetParent(Environment.ProcessPath)?.Parent?.Parent;
        string target;
        if (OperatingSystem.IsLinux()) target = LinuxLauncher.Executable();
        else
        {
            if (bundle == null || !bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ||
                !await MacBundleUpdate.IsCieBundle(bundle.FullName))
                throw new InvalidOperationException("请从「应用程序」打开 CIE，再进行卸载。");
            target = bundle.FullName;
        }

        var include = new CheckBox { Content = "同时将 CIE 安装的游戏实例与存档移入废纸篓" };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Label($"将 {target} 移入废纸篓。已导入的 .minecraft 目录和玩家资料会保留。"));
        panel.Children.Add(include);
        if (!await Dialog("卸载 CIE Launcher", panel, "移入废纸篓")) return;
        if (include.IsChecked == true)
        {
            var owned = _instances.Where(p => !p.Imported && Directory.Exists(p.BaseDirectory)).ToArray();
            foreach (var profile in owned)
            {
                var dir = new DirectoryInfo(profile.BaseDirectory);
                if (dir.LinkTarget != null || string.IsNullOrWhiteSpace(profile.InstallRootDirectory) ||
                    dir.Parent?.FullName != Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile.InstallRootDirectory)) ||
                    !File.Exists(Path.Combine(dir.FullName, "installed.txt")))
                    throw new InvalidOperationException("无法确认实例归属，请在已安装版本页检查 " + profile.DisplayName);
            }
            foreach (var profile in owned)
            {
                await MoveToTrash(profile.BaseDirectory);
                _instances.Remove(profile);
                _catalog.Save(_instances);
            }
        }
        await MoveToTrash(target);
        Close();
    }
    private static async Task MoveToTrash(string path)
    {
        var info = new ProcessStartInfo(OperatingSystem.IsLinux() ? "/usr/bin/gio" : "/usr/bin/osascript") { UseShellExecute = false };
        if (OperatingSystem.IsLinux())
        {
            info.ArgumentList.Add("trash");
            info.ArgumentList.Add("--");
        }
        else
        {
            info.ArgumentList.Add("-e");
            info.ArgumentList.Add("on run argv\nset targetFile to POSIX file (item 1 of argv) as alias\ntell application \"Finder\" to delete targetFile\nend run");
        }
        info.ArgumentList.Add(path);
        using var process = Process.Start(info)!;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new IOException("未能移入废纸篓，请检查文件权限和桌面环境。");
    }
}
