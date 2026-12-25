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

    internal static async Task InstallUpdateAsync(string archive)
    {
        var current = Executable();
        var staging = current + "." + Guid.NewGuid().ToString("N");
        var previous = staging + ".previous";
        try
        {
            await ExtractAsync(archive, staging);
            // Stage on the same filesystem so that the running binary can be replaced atomically.
            File.Replace(staging, current, previous);
            try
            {
                using var child = Process.Start(new ProcessStartInfo(current) { UseShellExecute = false })
                    ?? throw new IOException("无法重新启动 CIE。");
            }
            catch
            {
                File.Move(previous, current, true);
                throw;
            }
            File.Delete(previous);
        }
        finally { File.Delete(staging); }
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
