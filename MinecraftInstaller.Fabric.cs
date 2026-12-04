using System.IO;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CIE;

internal sealed partial class MinecraftInstaller
{
    private sealed record FabricProfile(string LoaderVersion, string Game, JsonElement Profile);
    private static async Task<FabricProfile> ResolveFabricProfileAsync(string game, string? requested, IProgress<InstallProgress> progress)
    {
        progress.Report(new("检查 Fabric 兼容版本…", 1));
        string endpoint = "https://meta.fabricmc.net/v2/versions/loader/" + Uri.EscapeDataString(game);
        using var response = await DownloadSource.GetSuccessfulResponseAsync(InstallerClient, endpoint);
        var versions = await response.Content.ReadFromJsonAsync<JsonElement>();
        var candidates = versions.EnumerateArray().Select(v => v.GetProperty("loader")).ToArray();
        var selected = string.IsNullOrWhiteSpace(requested)
            ? candidates.OrderByDescending(l => l.GetProperty("stable").GetBoolean()).FirstOrDefault()
            : candidates.FirstOrDefault(l => l.GetProperty("version").GetString() == requested);
        if (selected.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"Fabric 没有提供适用于 Minecraft {game} 的加载器 {requested}。");
        var version = SafeName(selected.GetProperty("version").GetString()!);
        using var profile = await DownloadSource.GetSuccessfulResponseAsync(InstallerClient, endpoint + "/" + Uri.EscapeDataString(version) + "/profile/json");
        var json = await profile.Content.ReadFromJsonAsync<JsonElement>();
        if (json.GetProperty("inheritsFrom").GetString() != game || json.GetProperty("id").GetString() != $"fabric-loader-{version}-{game}")
            throw new InvalidDataException("Fabric 配置与选定版本不符。");
        return new(version, game, json);
    }

    private static async Task InstallFabricProfileAsync(string instance, FabricProfile fabric, IProgress<InstallProgress> progress)
    {
        var tasks = new List<DownloadTask>();
        foreach (var library in fabric.Profile.GetProperty("libraries").EnumerateArray())
        {
            string[] parts = (library.GetProperty("name").GetString() ?? "").Split(':');
            if (parts.Length is < 3 or > 4 || parts.Any(p => !Regex.IsMatch(p, @"^[A-Za-z0-9_+.-]+$") || p.Contains("..") || p == "."))
                throw new InvalidDataException("Fabric 库坐标无效。");
            var relative = $"{parts[0].Replace('.', '/')}/{parts[1]}/{parts[2]}/{string.Join("-", parts.Skip(1))}.jar";
            string repo = library.GetProperty("url").GetString()!;
            if (!Uri.TryCreate(repo.TrimEnd('/') + "/" + relative, UriKind.Absolute, out var uri) || uri.Scheme != "https")
                throw new InvalidDataException("Fabric 库地址无效。");
            string? hash = library.TryGetProperty("sha1", out var digest) ? digest.GetString() : null;
            if (hash == null)
            {
                using var checksum = await DownloadSource.GetSuccessfulResponseAsync(InstallerClient, uri.AbsoluteUri + ".sha1");
                hash = (await checksum.Content.ReadAsStringAsync()).Trim().Split(' ')[0];
            }
            if (hash.Length != 40 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException("Fabric 库的 SHA-1 无效。");
            tasks.Add(new(uri.AbsoluteUri, SafeCombine(Path.Combine(instance, "libraries"), relative), hash));
        }
        await DownloadManyAsync(tasks, "安装 Fabric 客户端依赖", 94, 99, progress);
        var id = SafeName(fabric.Profile.GetProperty("id").GetString()!);
        var directory = Directory.CreateDirectory(Path.Combine(instance, "versions", id));
        var path = Path.Combine(directory.FullName, id + ".json");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { await File.WriteAllTextAsync(temp, fabric.Profile.GetRawText()); File.Move(temp, path, true); }
        finally { File.Delete(temp); }
    }
}
