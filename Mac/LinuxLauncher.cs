using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.Versioning;

namespace CIE;

[SupportedOSPlatform("linux")]
internal static class LinuxLauncher
{
    private const string Name = "CIE-Launcher";

    internal static string Executable()
    {
        var path = Environment.ProcessPath;
        if (path == null || Path.GetFileName(path) != Name || !File.Exists(path))
            throw new InvalidOperationException("请从 Linux 发行包中的 CIE-Launcher 打开启动器。");
        return path;
    }

    // A single-file .NET process can still load assemblies from its original path.
    // Start an independent helper while that path is intact. It alone owns the
    // staged files after Process.Start succeeds. Never interpolate paths into sh.
    private const string InstallScript = """
        parent=$1
        target=$2
        work=$3
        token=$4
        shift 4
        cleanup() {
            /bin/rm -f "$work/next" "$work/previous" "$work/ready"
            /bin/rmdir "$work"
        }
        rollback() {
            cleanup
            export CIE_UPDATE_RESULT=rollback
            exec "$target" "$@"
        }
        i=0
        while kill -0 "$parent" 2>/dev/null; do
            if [ "$i" -ge 150 ]; then cleanup; exit 1; fi
            /bin/sleep 0.2
            i=$((i + 1))
        done
        if [ ! -f "$target" ] || [ -L "$target" ]; then cleanup; exit 1; fi
        /bin/ln "$target" "$work/previous" 2>/dev/null ||
            /bin/cp -p "$target" "$work/previous" || rollback "$@"
        /bin/mv -fT "$work/next" "$target" || rollback "$@"
        CIE_UPDATE_RESULT="$token" "$target" "$@" &
        child=$!
        i=0
        while [ ! -f "$work/ready" ]; do
            if ! kill -0 "$child" 2>/dev/null; then
                if [ -f "$work/ready" ]; then break; fi
                /bin/mv -fT "$work/previous" "$target" || exit 1
                rollback "$@"
            fi
            # Never replace the executable of a slow but still running process.
            if [ "$i" -ge 300 ]; then exit 1; fi
            /bin/sleep 0.2
            i=$((i + 1))
        done
        cleanup
        """;

    internal static async Task InstallUpdateAsync(string archive, bool checkUi = false)
    {
        var current = Executable();
        var directory = Path.GetDirectoryName(current)!;
        var token = Guid.NewGuid().ToString("N");
        var work = Path.Combine(directory, ".cie-update-" + token);
        Directory.CreateDirectory(work, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var staging = Path.Combine(work, "next");
        try
        {
            await ExtractAsync(archive, staging);
            var start = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false, WorkingDirectory = directory,
                ArgumentList = { "-c", InstallScript.ReplaceLineEndings("\n"), "cie-update",
                    Environment.ProcessId.ToString(), current, work, token }
            };
            if (checkUi) start.ArgumentList.Add("--check-ui");
            using var helper = Process.Start(start) ?? throw new IOException("无法启动 Linux 更新程序。");
        }
        catch
        {
            File.Delete(staging);
            Directory.Delete(work);
            throw;
        }
    }

    internal static bool ConfirmWindowOpened()
    {
        var result = Environment.GetEnvironmentVariable("CIE_UPDATE_RESULT");
        Environment.SetEnvironmentVariable("CIE_UPDATE_RESULT", null);
        if (Guid.TryParseExact(result, "N", out _))
        {
            var directory = Path.GetDirectoryName(Executable())!;
            var work = Path.Combine(directory, ".cie-update-" + result);
            using var ready = new FileStream(Path.Combine(work, "ready"), FileMode.CreateNew, FileAccess.Write);
        }
        return result != "rollback";
    }

    internal static async Task ExtractAsync(string archive, string destination)
    {
        await using var compressed = File.OpenRead(archive);
        await using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        await using var reader = new TarReader(gzip);
        var entry = await reader.GetNextEntryAsync();
        if (entry?.Name != Name || entry.EntryType != TarEntryType.RegularFile ||
            entry.DataStream == null || entry.Length is <= 0 or > 512 * 1024 * 1024)
            throw new InvalidDataException("Linux 更新包中的启动器文件无效。");

        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await entry.DataStream.CopyToAsync(output);
        if (await reader.GetNextEntryAsync() != null)
            throw new InvalidDataException("Linux 更新包包含意外的文件。");
        File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
