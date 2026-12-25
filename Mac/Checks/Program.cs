using CIE;
using System.Diagnostics;

if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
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
var loader = await installer.InstallAsync(game, metadata.Url, progress, "Fabric", "check", "0.16.10", root);
var home = Path.Combine(root, "check");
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
await new GameLaunchService().LaunchAsync(profile, "CIETester", java, null, new(60, true));
var log = Path.Combine(home, "logs", "latest.log");
bool probed = false;
var deadline = DateTime.UtcNow.AddMinutes(3);
while (DateTime.UtcNow < deadline)
{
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
        if (content.Contains("block-atlas") || content.Contains("textures/atlas/blocks.png"))
        {
            Console.WriteLine($"Minecraft {game} + Fabric {loader} rendered with {GamePlatform.RuntimeKey(false)}.");
            return;
        }
    }
    await Task.Delay(1500);
}
if (File.Exists(log)) Console.Error.WriteLine(string.Join('\n', File.ReadLines(log).TakeLast(25)));
throw new Exception("Minecraft did not initialize the texture atlas within three minutes.");
