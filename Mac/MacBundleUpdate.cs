using System.Diagnostics;

namespace CIE;

internal static class MacBundleUpdate
{
    internal static async Task<bool> RestartWithUpdateAsync(string replacement)
    {
        var executable = Environment.ProcessPath;
        if (executable == null) return false;
        var bundle = Directory.GetParent(executable)?.Parent?.Parent;
        if (bundle?.Parent == null || !bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) return false;
        if (!await IsCieBundle(bundle.FullName) || !await IsCieBundle(replacement)) return false;
        if (await Execute("/usr/bin/codesign", "--verify", "--deep", "--strict", replacement) != 0)
            throw new InvalidDataException("更新应用的签名校验失败。");

        string stage;
        try { stage = Directory.CreateDirectory(Path.Combine(bundle.Parent.FullName, ".cie-update-" + Guid.NewGuid().ToString("N"))).FullName; }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return false; }
        var next = Path.Combine(stage, "new.app");
        if (await Execute("/usr/bin/ditto", replacement, next) != 0) return false;
        // All paths are passed as individual arguments. Keep the previous bundle until relaunch succeeds.
        var script = """
            for i in {1..100}; do
              if ! kill -0 "$1" 2>/dev/null; then break; fi
              sleep 0.2
            done
            if kill -0 "$1" 2>/dev/null; then exit 1; fi
            /bin/mv "$2" "$3/previous.app" || exit 1
            if /bin/mv "$3/new.app" "$2" && /usr/bin/open "$2"; then
              /bin/rm -rf "$3/previous.app"
              /bin/rmdir "$3"
            else
              if [[ -e "$2" ]]; then /bin/mv "$2" "$3/failed.app" || exit 1; fi
              /bin/mv "$3/previous.app" "$2" && /usr/bin/open "$2"
            fi
            """;
        var start = new ProcessStartInfo("/bin/bash") { UseShellExecute = false, WorkingDirectory = stage };
        foreach (var arg in new[] { "-c", script, "cie-update", Environment.ProcessId.ToString(), bundle.FullName, stage }) start.ArgumentList.Add(arg);
        using var helper = Process.Start(start);
        return helper != null;
    }

    internal static async Task<bool> IsCieBundle(string path)
    {
        var file = Path.Combine(path, "Contents", "Info.plist");
        if (!File.Exists(file)) return false;
        var lookup = new ProcessStartInfo("/usr/bin/plutil") { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var arg in new[] { "-extract", "CFBundleIdentifier", "raw", "-o", "-", file }) lookup.ArgumentList.Add(arg);
        using var p = Process.Start(lookup)!;
        string id = (await p.StandardOutput.ReadToEndAsync()).Trim(); await p.WaitForExitAsync();
        return p.ExitCode == 0 && id == "org.cie-community.launcher";
    }
    private static async Task<int> Execute(string file, params string[] args)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!; await p.WaitForExitAsync(); return p.ExitCode;
    }
}
