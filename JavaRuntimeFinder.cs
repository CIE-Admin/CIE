using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace CIE;

internal static class JavaRuntimeFinder
{
    internal static int Major(string component) => component switch
    {
        "jre-legacy" => 8, "java-runtime-alpha" => 16, "java-runtime-beta" or "java-runtime-gamma" or "java-runtime-gamma-snapshot" => 17,
        "java-runtime-delta" => 21, _ => 0
    };

    internal static string Cache(string instance, string component) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(instance))!, ".cie-java", RuntimeInformation.ProcessArchitecture.ToString(), component);

    internal static string? Find(string instance, string component, int major)
    {
        IEnumerable<string> InstalledAt(string location)
        {
            var privateRoot = Path.Combine(location, "runtime");
            var cache = Cache(location, component);
            yield return Path.Combine(privateRoot, component);
            if (File.Exists(Path.Combine(cache, ".complete"))) yield return cache;
            foreach (var directory in Children(privateRoot)) yield return directory;
            foreach (var directory in Children(Path.GetDirectoryName(cache)!))
                if (File.Exists(Path.Combine(directory, ".complete"))) yield return directory;
        }
        IEnumerable<string> Candidates()
        {
            foreach (var directory in InstalledAt(instance)) yield return directory;
            foreach (var p in new InstanceCatalog().Load().Where(p => !p.Imported && Path.IsPathFullyQualified(p.BaseDirectory)))
                foreach (var directory in InstalledAt(p.BaseDirectory)) yield return directory;
            if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } home) yield return home;
            foreach (var bin in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
                if (Path.IsPathFullyQualified(bin) && Path.GetDirectoryName(bin) is string parent) yield return parent;
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (var vendor in new[] { "Java", "Eclipse Adoptium", "Microsoft", "Zulu" })
                foreach (var directory in Children(Path.Combine(programs, vendor))) yield return directory;
        }
        foreach (var root in Candidates().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var java = Path.Combine(root, "bin", "java.exe");
            if (!File.Exists(java)) continue;
            try
            {
                if (!HasVm(root)) continue;
                var release = File.ReadAllText(Path.Combine(root, "release"));
                var version = Regex.Match(release, "(?m)^JAVA_VERSION=\"(?:1\\.)?(\\d+)");
                var arch = Regex.Match(release, "(?m)^OS_ARCH=\"([^\"]+)").Groups[1].Value;
                bool matches = RuntimeInformation.ProcessArchitecture switch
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

    internal static bool HasVm(string root) =>
        new[] { "bin/server/jvm.dll", "bin/client/jvm.dll", "jre/bin/server/jvm.dll", "jre/bin/client/jvm.dll" }
            .Any(relative => File.Exists(Path.Combine(root, relative)));

    private static string[] Children(string directory)
    {
        try { return Directory.GetDirectories(directory); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }
}
