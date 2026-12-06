using CIE;
using System.Diagnostics;

if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
var root = Directory.CreateTempSubdirectory("cie-mac-check-").FullName;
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
using var probe = Process.Start(new ProcessStartInfo(java, "-version") { UseShellExecute = false })!;
await probe.WaitForExitAsync();
if (probe.ExitCode != 0) throw new Exception("Java failed");
await new GameLaunchService().LaunchAsync(profile, "CIETester", java, null, new(60, true));
var log = Path.Combine(home, "logs", "latest.log");
var deadline = DateTime.UtcNow.AddMinutes(3);
while (DateTime.UtcNow < deadline)
{
    if (File.Exists(log))
    {
        var content = await File.ReadAllTextAsync(log);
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
