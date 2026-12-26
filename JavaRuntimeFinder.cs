using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CIE;

internal static class JavaRuntimeFinder
{
    internal static int Major(string component) => component switch
    {
        "jre-legacy" => 8, "java-runtime-alpha" => 16, "java-runtime-beta" or "java-runtime-gamma" or "java-runtime-gamma-snapshot" => 17,
        "java-runtime-delta" => 21, "java-runtime-epsilon" => 25, _ => 0
    };

    internal static string Cache(string instance, string component, bool intel = false) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(instance))!, ".cie-java", OperatingSystem.IsWindows() ? RuntimeInformation.ProcessArchitecture.ToString() : GamePlatform.RuntimeKey(intel), component);

    internal static string? Find(string instance, string component, int major, bool intel = false)
    {
        IEnumerable<string> InstalledAt(string location)
        {
            var privateRoot = Path.Combine(location, "runtime");
            var cache = Cache(location, component, intel);
            yield return Path.Combine(privateRoot, component);
            if (File.Exists(Path.Combine(cache, ".complete"))) yield return cache;
            foreach (var directory in Children(privateRoot)) yield return directory;
            foreach (var directory in Children(Path.GetDirectoryName(cache)!))
                if (File.Exists(Path.Combine(directory, ".complete"))) yield return directory;
        }
        IEnumerable<string> Candidates()
        {
            foreach (var directory in InstalledAt(instance)) yield return GamePlatform.Home(directory);
            foreach (var p in new InstanceCatalog().Load().Where(p => !p.Imported && Path.IsPathFullyQualified(p.BaseDirectory)))
                foreach (var directory in InstalledAt(p.BaseDirectory)) yield return GamePlatform.Home(directory);
            if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } home) yield return home;
            foreach (var bin in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (OperatingSystem.IsLinux() && Path.IsPathFullyQualified(bin) && File.Exists(Path.Combine(bin, "java")))
                {
                    var target = ResolveJavaHome(bin);
                    if (target != null) yield return target;
                }
                if (Path.IsPathFullyQualified(bin) && Path.GetDirectoryName(bin) is string parent) yield return parent;
            }
            if (OperatingSystem.IsLinux())
            {
                foreach (var directory in Children("/usr/lib/jvm")) yield return directory;
                yield break;
            }
            if (OperatingSystem.IsMacOS())
            {
                foreach (var bundle in Children("/Library/Java/JavaVirtualMachines")) yield return Path.Combine(bundle, "Contents", "Home");
                yield break;
            }
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (var vendor in new[] { "Java", "Eclipse Adoptium", "Microsoft", "Zulu" })
                foreach (var directory in Children(Path.Combine(programs, vendor))) yield return directory;
        }
        foreach (var root in Candidates().Distinct(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase))
        {
            var java = GamePlatform.Java(root);
            if (!IsRunnable(java)) continue;
            try
            {
                if (!HasVm(root)) continue;
                var release = File.ReadAllText(Path.Combine(root, "release"));
                var version = Regex.Match(release, "(?m)^JAVA_VERSION=\"(?:1\\.)?(\\d+)");
                var arch = Regex.Match(release, "(?m)^OS_ARCH=\"([^\"]+)").Groups[1].Value;
                if (OperatingSystem.IsLinux() && arch.Length == 0) arch = ReadLinuxArchitecture(java);
                bool matches = (intel ? Architecture.X64 : RuntimeInformation.ProcessArchitecture) switch
                {
                    Architecture.X64 => arch is "amd64" or "x86_64" or "x64",
                    Architecture.Arm64 => arch is "aarch64" or "arm64",
                    Architecture.X86 => arch is "x86" or "i386" or "i586" or "i686", _ => false
                };
                if (matches && int.TryParse(version.Groups[1].Value, out var actual) && actual == major) return java;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    // Mojang's stripped Linux runtimes omit OS_ARCH from the release file.
    private static string ReadLinuxArchitecture(string java)
    {
        using var stream = File.OpenRead(java);
        Span<byte> header = stackalloc byte[20];
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("\u007fELF"u8) || header[5] != 1) return "";
        return (header[4], System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header[18..])) switch
        {
            (2, 62) => "x86_64",
            (2, 183) => "aarch64",
            (1, 3) => "x86",
            _ => ""
        };
    }

    private static string? ResolveJavaHome(string bin)
    {
        try { return (File.ResolveLinkTarget(Path.Combine(bin, "java"), true) as FileInfo)?.Directory?.Parent?.FullName; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static bool IsRunnable(string java)
    {
        if (!File.Exists(java)) return false;
        if (!OperatingSystem.IsLinux()) return true;
        try
        {
            const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return (File.GetUnixFileMode(java) & execute) != 0;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static bool HasVm(string root)
    {
        string[] paths = OperatingSystem.IsLinux()
            ? ["lib/server/libjvm.so", "lib/amd64/server/libjvm.so", "jre/lib/amd64/server/libjvm.so"]
            : ["lib/server/libjvm.dylib", "jre/lib/server/libjvm.dylib", "bin/server/jvm.dll", "bin/client/jvm.dll", "jre/bin/server/jvm.dll", "jre/bin/client/jvm.dll"];
        return paths.Any(relative => File.Exists(Path.Combine(root, relative)));
    }

    private static string[] Children(string directory)
    {
        try { return Directory.GetDirectories(directory); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }
}
