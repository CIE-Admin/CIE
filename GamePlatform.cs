using System.IO;
using System.Runtime.InteropServices;

namespace CIE;

internal static class GamePlatform
{
    internal static string Os => OperatingSystem.IsMacOS() ? "osx" : "windows";
    internal static string NativeClassifier => OperatingSystem.IsMacOS() ? "natives-macos" : "natives-windows";
    internal static string Home(string runtime) => OperatingSystem.IsMacOS() ? Path.Combine(runtime, "jre.bundle", "Contents", "Home") : runtime;
    internal static string JavaName => OperatingSystem.IsMacOS() ? "java" : "java.exe";
    internal static string Java(string home) => Path.Combine(home, "bin", JavaName);
    internal static bool NeedsIntel(string game) =>
        OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64 &&
        Version.TryParse(game, out var v) && v.Major == 1 && v.Minor < 19;
    internal static string RuntimeKey(bool intel) => OperatingSystem.IsMacOS()
        ? !intel && RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "mac-os-arm64" : "mac-os"
        : "windows-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
    internal static StringComparison Paths => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
