using System.IO;
using System.Runtime.InteropServices;

namespace CIE;

internal static class GamePlatform
{
    internal static string Os => OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "osx" : "windows";
    internal static string NativeClassifier => OperatingSystem.IsMacOS() ? "natives-macos" : "natives-" + Os;
    internal static string Home(string runtime) => OperatingSystem.IsMacOS() ? Path.Combine(runtime, "jre.bundle", "Contents", "Home") : runtime;
    internal static string JavaName => OperatingSystem.IsWindows() ? "java.exe" : "java";
    internal static string Java(string home) => Path.Combine(home, "bin", JavaName);
    internal static bool NeedsIntel(string game) =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64 &&
        Version.TryParse(game, out var v) && v.Major == 1 && v.Minor < 19;
    internal static string RuntimeKey(bool intel)
    {
        var arch = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsLinux())
            return arch == Architecture.X64 ? "linux" : throw new PlatformNotSupportedException("Linux 版目前支持 x86-64 处理器。");
        if (OperatingSystem.IsMacOS()) return !intel && arch == Architecture.Arm64 ? "mac-os-arm64" : "mac-os";
        return "windows-" + arch.ToString().ToLowerInvariant();
    }
    internal static StringComparison Paths => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
