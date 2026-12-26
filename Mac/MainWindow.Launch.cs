using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;

namespace CIE;

public partial class MainWindow
{
    private readonly TextBlock launchStatus = Label("");
    private readonly Button cancelPreparation = new() { Content = "取消准备", IsVisible = false };
    private CancellationTokenSource? preparation;
    private Button? launchButton;
    private bool startingGame;
    private int launchNumber;

    private void SetStarting(bool starting)
    {
        startingGame = starting;
        if (launchButton == null) return;
        launchButton.IsEnabled = !starting;
        launchButton.Content = starting ? "正在启动…" : "▶  启动游戏";
    }

    private async Task StartAndTrackGame(InstanceProfile profile, string name)
    {
        if (startingGame) return;
        using var cancel = new CancellationTokenSource();
        var ct = cancel.Token;
        preparation = cancel;
        cancelPreparation.IsVisible = true;
        SetStarting(true);
        var number = ++launchNumber;
        var tracking = false;
        var watch = Stopwatch.StartNew();
        var stage = "检查 Java";
        void Update() => launchStatus.Text = $"{profile.DisplayName} · {stage} · {(int)watch.Elapsed.TotalSeconds} 秒";
        void Report(string message)
        {
            if (preparation != cancel) return;
            stage = message;
            Update();
        }
        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tick.Tick += (_, _) => Update();
        tick.Start();
        GameStatusText.Text = "";
        Update();
        try
        {
            var progress = new Progress<InstallProgress>(item => Report(item.Message));
            if (profile.Imported) await _installer.PrepareImportedLibrariesAsync(profile, progress, ct);
            var java = await _installer.EnsureJavaRuntimeAsync(profile, progress, ct);
            if (account != null)
            {
                Report("正在验证 LittleSkin 会话…");
                var valid = await LittleSkinService.ResumeAsync(account, ct);
                if (!ReferenceEquals(account, valid))
                {
                    account = valid;
                    if (rememberSession) sessions.Save(valid);
                }
            }
            Report("正在准备游戏文件…");
            var feedback = new Progress<string>(Report);
            var performance = new GamePerformanceSettings(prefs.Fps, prefs.Optimize);
            var monitor = new GameStartupMonitor(account);
            var process = await Task.Run(() => _game.StartProcessAsync(profile, name, java, account, performance,
                ct, monitor.Observe, feedback), ct);
            _ = FollowGame(process, profile.DisplayName, monitor, watch, number);
            tracking = true;
            profile.LastPlayed = DateTime.Now;
            _catalog.Save(_instances);
        }
        catch (SessionExpiredException)
        {
            account = null;
            rememberSession = false;
            sessions.Clear();
            Show("主页");
            launchStatus.Text = "LittleSkin 登录已过期，请重新登录。";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            launchStatus.Text = "已取消启动。已校验的下载文件可以继续使用。";
        }
        catch (Exception ex)
        {
            launchStatus.Text = $"{stage} · " + (ex is OperationCanceledException ? "连接超时，请检查网络后重试。" : "启动失败。");
            ShowDiagnosticsPopup(profile, ex);
        }
        finally
        {
            tick.Stop();
            preparation = null;
            cancelPreparation.IsVisible = false;
            if (!tracking) SetStarting(false);
        }
    }

    private async Task FollowGame(Process process, string version, GameStartupMonitor monitor, Stopwatch watch, int number)
    {
        using (process)
        {
            try
            {
                var exit = process.WaitForExitAsync();
                while (!exit.IsCompleted && launchNumber == number)
                {
                    var seconds = (int)watch.Elapsed.TotalSeconds;
                    if (monitor.Ready)
                    {
                        launchStatus.Text = $"{version} · 游戏运行中 · 启动用时 {seconds} 秒";
                        SetStarting(false);
                        break;
                    }
                    launchStatus.Text = $"{version} · {monitor.Stage} · {seconds} 秒" +
                        (seconds >= 60 ? "　首次启动或模组较多时需要更长时间。" : "");
                    if (seconds >= 180) SetStarting(false);
                    await Task.WhenAny(exit, Task.Delay(750));
                }
                await exit;
                var status = monitor.Ready && process.ExitCode == 0
                    ? "游戏已退出。"
                    : $"游戏在{monitor.Stage}时退出，退出码 {process.ExitCode}。";
                if (process.ExitCode != 0 || !monitor.Ready)
                {
                    var path = DiagnosticLogger.WriteError("游戏进程", $"{version} · {status}\n{monitor.Details()}");
                    if (path.Length > 0) status += " 可在「故障排查 → 最近错误」查看详情。";
                }
                if (launchNumber == number) launchStatus.Text = $"{version} · {status}";
            }
            catch (Exception ex)
            {
                DiagnosticLogger.WriteError("游戏进程", ex.Message);
                if (launchNumber == number) launchStatus.Text = "无法继续跟踪游戏，请查看游戏日志。";
            }
            finally { if (launchNumber == number) SetStarting(false); }
        }
    }
}

internal sealed class GameStartupMonitor(LittleSkinLogin? session)
{
    private readonly Queue<string> recent = new();
    private volatile int phase;
    internal bool Ready => phase == 4;
    internal string Stage => phase switch
    {
        1 => "加载模组与游戏组件",
        2 => "初始化游戏窗口",
        3 => "加载材质和资源",
        4 => "运行中",
        _ => "Java 已启动，等待 Minecraft 响应"
    };

    internal void Observe(string line)
    {
        lock (recent)
        {
            if (line.Contains("textures/atlas/blocks.png") || line.Contains("block-atlas") ||
                line.Contains("Created:") && line.Contains("textures-atlas") || line.Contains("Connecting to ") ||
                line.Contains("Starting integrated minecraft server"))
                phase = 4;
            else if (phase < 3 && line.Contains("Reloading ResourceManager")) phase = 3;
            else if (phase < 2 && (line.Contains("Backend library: LWJGL") || line.Contains("LWJGL Version:"))) phase = 2;
            else if (phase < 1 && (line.Contains("Loading Minecraft") || line.Contains("Setting user:") || line.Contains("ModLauncher"))) phase = 1;

            if (line.Contains("accessToken", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("clientToken", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("authlibinjector.yggdrasil.prefetched", StringComparison.OrdinalIgnoreCase)) return;
            if (session != null)
            {
                if (session.AccessToken.Length > 0) line = line.Replace(session.AccessToken, "[已隐藏]");
                if (session.ClientToken.Length > 0) line = line.Replace(session.ClientToken, "[已隐藏]");
            }
            recent.Enqueue(line.Length > 800 ? line[..800] : line);
            if (recent.Count > 40) recent.Dequeue();
        }
    }

    internal string Details()
    {
        lock (recent) return string.Join(Environment.NewLine, recent);
    }
}
