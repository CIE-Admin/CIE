using CIE;
using System.Diagnostics;

if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
// Only the standalone test executable accepts a local update fixture.
if (OperatingSystem.IsLinux() && args is ["--probe-update", var package])
{
    var before = new FileInfo(LinuxLauncher.Executable()).Length;
    await LinuxLauncher.InstallUpdateAsync(package, checkUi: true);
    await Task.Delay(600);
    if (new FileInfo(LinuxLauncher.Executable()).Length != before)
        throw new Exception("The updater replaced a live single-file bundle.");
    return;
}
if (OperatingSystem.IsLinux() && args is ["--check-ui"])
{
    if (LinuxLauncher.ConfirmWindowOpened()) throw new Exception("Missing rollback status.");
    File.WriteAllText("rollback.ok", "restored");
    return;
}
var root = Directory.CreateTempSubdirectory("cie-desktop-check-").FullName;
if (OperatingSystem.IsLinux())
{
    var executable = Path.Combine(root, "CIE-Launcher");
    await LinuxLauncher.ExtractAsync(Path.Combine("dist", LauncherUpdateService.PackageName), executable);
    using var ui = Process.Start(new ProcessStartInfo(executable, "--check-ui") { UseShellExecute = false })!;
    await ui.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
    if (ui.ExitCode != 0) throw new Exception("Linux update package could not open its window.");
}
const string game = "1.21.1";
var metadata = (await new MinecraftVersionService().GetManifestAsync()).Versions.Single(v => v.Id == game);
var installer = new MinecraftInstaller();
var progress = new Progress<InstallProgress>();
var home = Path.Combine(root, "check");
if (OperatingSystem.IsLinux())
{
    var cache = JavaRuntimeFinder.Cache(home, "java-runtime-delta");
    var downloaded = await MinecraftInstaller.DownloadRuntimeAsync(cache, "java-runtime-delta", progress, false, default);
    if (JavaRuntimeFinder.Find(home, "java-runtime-delta", 21) != downloaded)
        throw new Exception("Downloaded Java 21 was not reusable.");
    Console.WriteLine("Downloaded Mojang Java 21 and found it again in the private cache.");
    await CheckLinuxLoginAsync(root, downloaded);
}
var loader = await installer.InstallAsync(game, metadata.Url, progress, "Fabric", "check", "0.16.10", root);
var id = $"fabric-loader-{loader}-{game}";
var profile = new InstanceProfile { Id = "test", BaseDirectory = home, GameDirectory = home,
    GameVersion = game, Loader = "Fabric", VersionJsonPath = Path.Combine(home, "versions", id, id+".json") };
var java = await installer.EnsureJavaRuntimeAsync(profile, progress);
if (OperatingSystem.IsLinux())
{
    var cached = JavaRuntimeFinder.Find(home, "java-runtime-delta", 21);
    if (cached != java || !Directory.EnumerateFiles(Path.Combine(home, "libraries"), "*-natives-linux.jar", SearchOption.AllDirectories).Any())
        throw new Exception("Linux Java reuse or native library selection failed.");
}
using var probe = Process.Start(new ProcessStartInfo(java, "-version") { UseShellExecute = false })!;
await probe.WaitForExitAsync();
if (probe.ExitCode != 0) throw new Exception("Java failed");
var monitor = new GameStartupMonitor(null);
using var client = await new GameLaunchService().StartProcessAsync(profile, "CIETester", java, null, new(60, true), default, monitor.Observe);
var log = Path.Combine(home, "logs", "latest.log");
bool probed = false;
var deadline = DateTime.UtcNow.AddMinutes(3);
while (DateTime.UtcNow < deadline)
{
    if (client.HasExited)
        throw new Exception($"Minecraft exited early ({client.ExitCode}). {monitor.Details()}");
    if (File.Exists(log))
    {
        var content = await File.ReadAllTextAsync(log);
        if (!probed && content.Contains("Backend library: LWJGL") && Environment.GetEnvironmentVariable("CIE_GL_PROBE") is { } tool)
        {
            string classifier = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "natives-macos-arm64.jar" : "natives-macos.jar";
            var glfwJar = Directory.GetFiles(Path.Combine(home, "libraries", "org", "lwjgl", "lwjgl-glfw"), "*" + classifier, SearchOption.AllDirectories).Single();
            using var jar = System.IO.Compression.ZipFile.OpenRead(glfwJar);
            var entry = jar.Entries.First(e => e.Name.StartsWith("libglfw") && e.Name.EndsWith(".dylib"));
            var glfw = Path.Combine(root,entry.Name);
            System.IO.Compression.ZipFileExtensions.ExtractToFile(entry, glfw, true);
            if (glfw != null)
            {
                probed = true;
                var native = new ProcessStartInfo(tool) { UseShellExecute = false };
                native.ArgumentList.Add(glfw);
                using var check = Process.Start(native)!;
                await check.WaitForExitAsync();
                if (check.ExitCode == 77 && content.Contains("Loading Minecraft " + game) && content.Contains("Setting user: CIETester"))
                {
                    Console.WriteLine("::notice::Minecraft, Fabric and LWJGL initialized. This runner cannot create a core-profile OpenGL window; in-game rendering requires a graphics-capable Mac.");
                    return;
                }
                if (check.ExitCode != 0) throw new Exception("Native GLFW diagnostic failed");
            }
        }
        if (monitor.Ready && (content.Contains("block-atlas") || content.Contains("textures/atlas/blocks.png")))
        {
            Console.WriteLine($"Minecraft {game} + Fabric {loader} rendered with {GamePlatform.RuntimeKey(false)}.");
            return;
        }
    }
    await Task.Delay(1500);
}
if (File.Exists(log)) Console.Error.WriteLine(string.Join('\n', File.ReadLines(log).TakeLast(25)));
throw new Exception("Minecraft did not initialize the texture atlas within three minutes.");

static async Task CheckLinuxLoginAsync(string root, string java)
{
    var store = new LittleSkinSessionStore(root);
    var login = new LittleSkinLogin
    {
        AccessToken = Guid.NewGuid().ToString("N"), ClientToken = Guid.NewGuid().ToString("N"),
        SelectedProfile = new LittleSkinProfile(Guid.NewGuid().ToString("N"), "Test")
    };
    store.Save(login);
    if (new LittleSkinSessionStore(root).Load()?.AccessToken != login.AccessToken)
        throw new Exception("Session could not be restored.");
    store.Clear();
    if (store.Load() != null) throw new Exception("Session still present after logout.");
    var monitor = new GameStartupMonitor(login);
    monitor.Observe("Backend library: LWJGL " + login.AccessToken);
    if (monitor.Ready || monitor.Details().Contains(login.AccessToken)) throw new Exception("Startup status or redaction failed.");
    Console.WriteLine("Checked private session storage, logout, and diagnostic redaction.");

    var jar = await LittleSkinService.GetAgentAsync(default);
    var start = new ProcessStartInfo(java) { UseShellExecute = false };
    start.ArgumentList.Add(await LittleSkinService.GetMetadataAsync(default));
    start.ArgumentList.Add($"-javaagent:{jar}={LittleSkinService.Server}");
    start.ArgumentList.Add("-version");
    using var agent = Process.Start(start)!;
    await agent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(35));
    if (agent.ExitCode != 0) throw new Exception("LittleSkin Java agent startup failed.");
    Console.WriteLine("Initialized authlib-injector with LittleSkin public metadata.");
}
