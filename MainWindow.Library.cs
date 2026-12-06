using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Net.Http;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace CIE;

public partial class MainWindow
{
    private static readonly HttpClient ModrinthClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly HttpClient McmodClient = new() { Timeout = TimeSpan.FromSeconds(7) };
    private static readonly Dictionary<string, string[]> ModrinthChineseAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["投影"] = ["litematica", "schematica", "schematic"],
        ["小地图"] = ["xaero minimap", "journeymap", "voxelmap"],
        ["世界地图"] = ["xaero world map", "journeymap", "voxelmap"],
        ["地图"] = ["xaero world map", "journeymap", "voxelmap"],
        ["光影"] = ["iris shaders", "oculus shaders", "shader"],
        ["着色器"] = ["iris shaders", "oculus shaders", "shader"],
        ["优化"] = ["sodium", "lithium", "ferritecore", "modernfix"],
        ["性能"] = ["sodium", "lithium", "ferritecore", "modernfix"],
        ["物品管理"] = ["jei", "rei", "emi"],
        ["合成表"] = ["jei", "rei", "emi"],
        ["苹果皮"] = ["appleskin"],
        ["连锁挖矿"] = ["veinminer", "ultimine"],
        ["连锁"] = ["veinminer", "ultimine"],
        ["背包整理"] = ["inventory profiles next", "inventory sorter"],
        ["整理背包"] = ["inventory profiles next", "inventory sorter"],
        ["动态光源"] = ["dynamic lights", "lambdynamiclights"],
        ["光源"] = ["dynamic lights", "lambdynamiclights"],
        ["玉"] = ["jade"],
        ["农夫乐事"] = ["farmers delight"],
        ["小地图模组"] = ["xaero minimap", "journeymap", "voxelmap"]
    };
    private static ModEntry InspectMod(string path, string gameVersion)
    {
        var enabled = path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
        var displayName = Path.GetFileName(path).Replace(".jar.disabled", "", StringComparison.OrdinalIgnoreCase).Replace(".jar", "", StringComparison.OrdinalIgnoreCase);
        var version = "未知";
        var compatibility = "未发现版本信息";
        var modId = "";
        var dependencies = new List<string>();
        var loadAfter = new List<string>();
        var loadBefore = new List<string>();
        string? modrinthProjectId = null;
        try
        {
            using var archive = ZipFile.OpenRead(path);
            var fabric = archive.GetEntry("fabric.mod.json");
            if (fabric is not null)
            {
                using var stream = fabric.Open();
                using var json = System.Text.Json.JsonDocument.Parse(stream);
                var root = json.RootElement;
                if (root.TryGetProperty("id", out var id)) modId = id.GetString() ?? "";
                if (root.TryGetProperty("version", out var ver)) version = ver.ToString();
                if (root.TryGetProperty("depends", out var depends) && depends.TryGetProperty("minecraft", out var mc))
                    compatibility = RangeSupports(mc.ToString(), gameVersion) ? "版本范围匹配" : "Minecraft 版本可能不兼容";
                if (root.TryGetProperty("depends", out depends) && depends.ValueKind == System.Text.Json.JsonValueKind.Object)
                    dependencies.AddRange(depends.EnumerateObject().Select(p => p.Name).Where(id => id is not ("minecraft" or "java")));
                if (root.TryGetProperty("breaks", out var breaks) && breaks.ValueKind == System.Text.Json.JsonValueKind.Object)
                    dependencies.AddRange(breaks.EnumerateObject().Select(p => "!" + p.Name));
                if (root.TryGetProperty("suggests", out var suggests) && suggests.ValueKind == System.Text.Json.JsonValueKind.Object)
                    dependencies.AddRange(suggests.EnumerateObject().Select(p => "?" + p.Name));
                if (root.TryGetProperty("load_after", out var after) && after.ValueKind == System.Text.Json.JsonValueKind.Array)
                    loadAfter.AddRange(after.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String).Select(e => e.GetString()!));
                if (root.TryGetProperty("load_before", out var before) && before.ValueKind == System.Text.Json.JsonValueKind.Array)
                    loadBefore.AddRange(before.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String).Select(e => e.GetString()!));
                if (root.TryGetProperty("update", out var update) && update.TryGetProperty("modrinth", out var projectId))
                    modrinthProjectId = projectId.GetString();
            }
            else if (archive.GetEntry("META-INF/mods.toml") is not null)
            {
                using var stream = archive.GetEntry("META-INF/mods.toml")!.Open();
                using var reader = new StreamReader(stream);
                var toml = reader.ReadToEnd();
                var ownMod = Regex.Match(toml, @"(?is)\[\[mods\]\](?<section>.*?)(?=\[\[|\z)");
                var ownId = Regex.Match(ownMod.Groups["section"].Value, @"(?im)^\s*modId\s*=\s*['""](?<id>[^'""]+)['""]");
                if (ownId.Success) modId = ownId.Groups["id"].Value;
                var mismatch = false;
                var hasMinecraftDependency = false;
                foreach (Match section in Regex.Matches(toml, @"(?is)\[\[dependencies\.[^\]]+\]\](?<section>.*?)(?=\[\[|\z)"))
                {
                    var text = section.Groups["section"].Value;
                    var targetId = Regex.Match(text, @"(?im)^\s*modId\s*=\s*['""](?<id>[^'""]+)['""]");
                    if (!targetId.Success) continue;
                    var depId = targetId.Groups["id"].Value;
                    var range = Regex.Match(text, @"(?im)^\s*versionRange\s*=\s*['""](?<range>[^'""]+)['""]");
                    if (depId.Equals("minecraft", StringComparison.OrdinalIgnoreCase))
                    {
                        hasMinecraftDependency = true;
                        if (range.Success && !RangeSupports(range.Groups["range"].Value, gameVersion)) mismatch = true;
                    }
                    else
                    {
                        var mandatory = !Regex.IsMatch(text, @"(?im)^\s*mandatory\s*=\s*false");
                        if (mandatory) dependencies.Add(depId);
                        var ordering = Regex.Match(text, @"(?im)^\s*ordering\s*=\s*['""](?<order>BEFORE|AFTER)['""]");
                        if (ordering.Success && ordering.Groups["order"].Value.Equals("AFTER", StringComparison.OrdinalIgnoreCase)) loadAfter.Add(depId);
                        if (ordering.Success && ordering.Groups["order"].Value.Equals("BEFORE", StringComparison.OrdinalIgnoreCase)) loadBefore.Add(depId);
                    }
                }
                compatibility = mismatch ? "Minecraft 版本不匹配" : hasMinecraftDependency ? "Forge 版本范围匹配" : "Forge MOD；未声明 Minecraft 版本范围";
            }
        }
        catch { compatibility = "MOD 文件读取失败"; }
        return new ModEntry(path, displayName, version, enabled, compatibility, modrinthProjectId, modId, dependencies.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), loadAfter.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), loadBefore.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static void CheckModDependenciesAndOrder(List<ModEntry> mods)
    {
        var enabledIds = mods.Where(m => m.Enabled && !string.IsNullOrWhiteSpace(m.ModId))
            .Select(m => m.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
        {
            if (!mod.Enabled) { mod.DependencyStatus = "未启用"; mod.LoadOrderStatus = "未参与加载"; continue; }
            var missing = mod.Dependencies.Where(dep => !dep.StartsWith('!') && !dep.StartsWith('?') && !enabledIds.Contains(dep)).ToList();
            var disabledConflicts = mod.Dependencies.Where(dep => dep.StartsWith('!') && enabledIds.Contains(dep[1..])).Select(dep => dep[1..]).ToList();
            var optionalMissing = mod.Dependencies.Where(dep => dep.StartsWith('?') && !enabledIds.Contains(dep[1..])).ToList();
            mod.DependencyStatus = missing.Count > 0 ? $"缺少：{string.Join(", ", missing)}"
                : disabledConflicts.Count > 0 ? $"冲突：{string.Join(", ", disabledConflicts)}"
                : optionalMissing.Count > 0 ? $"可选未装：{string.Join(", ", optionalMissing.Select(x => x[1..]))}"
                : "依赖齐全";
            var absentOrderTargets = mod.LoadAfter.Concat(mod.LoadBefore).Where(id => !enabledIds.Contains(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            mod.LoadOrderStatus = absentOrderTargets.Count > 0 ? $"顺序目标未装：{string.Join(", ", absentOrderTargets)}"
                : mod.LoadAfter.Length + mod.LoadBefore.Length > 0 ? "依赖已标注顺序；由加载器排序"
                : "未声明顺序；由加载器处理";
        }
    }

    private static bool RangeSupports(string range, string gameVersion)
    {
        if (range.Contains(gameVersion, StringComparison.OrdinalIgnoreCase) || range.Contains('*') || range is "" or "*") return true;
        var bracket = Regex.Match(range, @"^[\[(]\s*(?<min>[^,]*)\s*,\s*(?<max>.*?)\s*[\])]$");
        if (bracket.Success)
        {
            var lower = bracket.Groups["min"].Value.Trim();
            var upper = bracket.Groups["max"].Value.Trim();
            var lowerCompare = lower.Length == 0 ? 1 : CompareVersions(gameVersion, lower);
            var upperCompare = upper.Length == 0 ? -1 : CompareVersions(gameVersion, upper);
            return (lower.Length == 0 || lowerCompare > 0 || (range[0] == '[' && lowerCompare == 0))
                && (upper.Length == 0 || upperCompare < 0 || (range[^1] == ']' && upperCompare == 0));
        }
        var constraints = Regex.Matches(range, @"(?<op>>=|<=|>|<|=)\s*(?<version>\d+(?:\.\d+){1,3})");
        if (constraints.Count == 0) return false;
        foreach (Match constraint in constraints)
        {
            var comparison = CompareVersions(gameVersion, constraint.Groups["version"].Value);
            var ok = constraint.Groups["op"].Value switch
            {
                ">=" => comparison >= 0, "<=" => comparison <= 0, ">" => comparison > 0, "<" => comparison < 0, _ => comparison == 0
            };
            if (!ok) return false;
        }
        return true;
    }

    private static int CompareVersions(string left, string right)
    {
        var a = Regex.Matches(left, @"\d+").Select(m => int.Parse(m.Value)).ToArray();
        var b = Regex.Matches(right, @"\d+").Select(m => int.Parse(m.Value)).ToArray();
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var av = i < a.Length ? a[i] : 0;
            var bv = i < b.Length ? b[i] : 0;
            var comparison = av.CompareTo(bv);
            if (comparison != 0) return comparison;
        }
        return 0;
    }

    private static string BuildModrinthFacets(InstanceProfile profile)
    {
        var facets = new List<string[]> { new[] { "project_type:mod" }, new[] { $"versions:{profile.GameVersion}" } };
        var loader = GetModrinthLoader(profile);
        if (!string.IsNullOrWhiteSpace(loader)) facets.Add(new[] { $"categories:{loader}" });
        return Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(facets));
    }

    private static bool ContainsChinese(string text) => text.Any(character => character is >= '\u4e00' and <= '\u9fff');

    private async Task<List<ModrinthProjectHit>> BuildChineseModResultsAsync(List<McmodSearchHit> entries, string encodedFacets)
    {
        using var semaphore = new SemaphoreSlim(4);
        var lookupTasks = entries.Take(15).Select(async entry =>
        {
            if (string.IsNullOrWhiteSpace(entry.EnglishTitle))
                return (entry, hits: new List<ModrinthProjectHit>());
            await semaphore.WaitAsync();
            try { return (entry, hits: await SearchModrinthProjectsAsync(entry.EnglishTitle, encodedFacets)); }
            finally { semaphore.Release(); }
        });
        var lookups = await Task.WhenAll(lookupTasks);
        var result = new List<ModrinthProjectHit>();
        var matchedProjectIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (entry, hits) in lookups)
        {
            var matching = hits
                .Select(hit => (hit, score: GetMcmodMatchScore(entry.EnglishTitle, hit)))
                .Where(item => item.score > 0)
                .OrderByDescending(item => item.score)
                .ThenByDescending(item => ParseDownloadCount(item.hit.Downloads))
                .Take(3)
                .ToList();
            foreach (var item in matching)
            {
                if (!matchedProjectIds.Add(item.hit.ProjectId)) continue;
                item.hit.Title = FormatLocalizedModName(entry.ChineseTitle, entry.EnglishTitle);
                item.hit.WikiUrl = entry.WikiUrl;
                item.hit.DownloadUrl = entry.DownloadUrl;
                result.Add(item.hit);
            }
            if (matching.Count == 0)
            {
                result.Add(new ModrinthProjectHit
                {
                    Title = FormatLocalizedModName(entry.ChineseTitle, entry.EnglishTitle),
                    EnglishTitle = entry.EnglishTitle,
                    Description = "MC 百科词条。点击“查看下载方式”可确认授权状态及作者提供的下载来源。",
                    Author = "MC 百科",
                    Downloads = "—",
                    WikiUrl = entry.WikiUrl,
                    DownloadUrl = entry.DownloadUrl
                });
            }
        }
        return result.Take(100).ToList();
    }

    private static int GetMcmodMatchScore(string englishTitle, ModrinthProjectHit hit)
    {
        var expected = NormalizeModName(englishTitle);
        var title = NormalizeModName(hit.Title);
        var slug = NormalizeModName(hit.Slug);
        if (expected.Length < 3 || (title.Length == 0 && slug.Length == 0)) return 0;
        if (title == expected || slug == expected) return 100;
        if (title.Contains(expected, StringComparison.Ordinal) || expected.Contains(title, StringComparison.Ordinal)) return 80;
        if (slug.Contains(expected, StringComparison.Ordinal) || expected.Contains(slug, StringComparison.Ordinal)) return 70;
        return 0;
    }

    private static long ParseDownloadCount(string value)
    {
        var digits = Regex.Replace(value ?? "", "[^0-9]", "");
        return long.TryParse(digits, out var count) ? count : 0;
    }

    private static string NormalizeModName(string value) => Regex.Replace(value ?? "", "[^A-Za-z0-9]", "").ToLowerInvariant();

    private static string FormatLocalizedModName(string chineseTitle, string englishTitle) =>
        string.IsNullOrWhiteSpace(englishTitle) ? chineseTitle : $"{chineseTitle}（{englishTitle}）";

    private async Task<List<McmodSearchHit>> SearchMcmodEntriesAsync(string query)
    {
        using var response = await McmodClient.GetAsync($"https://search.mcmod.cn/s?key={Uri.EscapeDataString(query)}&filter=1&mold=1");
        if (!response.IsSuccessStatusCode) return [];
        var html = await response.Content.ReadAsStringAsync();
        var anchors = Regex.Matches(html,
            "<a[^>]+href=[\\\"'](?<url>[^\\\"']*/class/(?<id>\\d+)\\.html[^\\\"']*)[\\\"'][^>]*>(?<title>.*?)</a>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var entries = new List<McmodSearchHit>();
        foreach (Match anchor in anchors)
        {
            if (!anchor.Success) continue;
            var title = System.Net.WebUtility.HtmlDecode(Regex.Replace(anchor.Groups["title"].Value, "<.*?>", "")).Trim();
            if (string.IsNullOrWhiteSpace(title)) continue;
            var localized = Regex.Match(title, "^(?<chinese>.*?)\\s*[（(](?<english>[^()（）]+)[）)]\\s*$");
            var chineseTitle = localized.Success ? localized.Groups["chinese"].Value.Trim() : title;
            var englishTitle = localized.Success ? localized.Groups["english"].Value.Trim() : "";
            var id = anchor.Groups["id"].Value;
            var wikiUrl = Uri.TryCreate(anchor.Groups["url"].Value, UriKind.Absolute, out var absolute)
                ? absolute.ToString() : new Uri(new Uri("https://www.mcmod.cn"), anchor.Groups["url"].Value).ToString();
            var entry = new McmodSearchHit(chineseTitle, englishTitle, wikiUrl, $"https://www.mcmod.cn/download/{id}.html");
            if (!entries.Any(existing => existing.WikiUrl.Equals(entry.WikiUrl, StringComparison.OrdinalIgnoreCase)))
                entries.Add(entry);
            if (entries.Count >= 30) break;
        }
        return entries;
    }

    private static List<string> GetModrinthSearchTerms(string query)
    {
        var terms = new List<string> { query };
        foreach (var (chinese, aliases) in ModrinthChineseAliases)
        {
            if (query.Contains(chinese, StringComparison.OrdinalIgnoreCase))
                terms.AddRange(aliases);
        }

        return terms.Where(term => !string.IsNullOrWhiteSpace(term))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();
    }

    private static async Task<List<ModrinthProjectHit>> SearchModrinthProjectsAsync(string term, string encodedFacets, string index = "relevance")
    {
        var query = string.IsNullOrWhiteSpace(term) ? "" : $"query={Uri.EscapeDataString(term)}&";
        var url = $"https://api.modrinth.com/v2/search?{query}facets={encodedFacets}&index={Uri.EscapeDataString(index)}&limit=100";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("CIE-Launcher/0.1.0 (desktop launcher)");
        using var response = await ModrinthClient.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var json = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return json.RootElement.GetProperty("hits").EnumerateArray().Select(hit =>
        {
            var titleText = hit.TryGetProperty("title", out var title) ? title.GetString() ?? "" : "";
            return new ModrinthProjectHit
            {
                ProjectId = hit.GetProperty("project_id").GetString() ?? "",
                Slug = hit.TryGetProperty("slug", out var slug) ? slug.GetString() ?? "" : "",
                Title = titleText,
                EnglishTitle = titleText,
                Description = hit.TryGetProperty("description", out var description) ? description.GetString() ?? "" : "",
                Author = hit.TryGetProperty("author", out var author) ? author.GetString() ?? "" : "",
                Downloads = hit.TryGetProperty("downloads", out var downloads) ? downloads.GetInt64().ToString("N0") : "—",
                IconUrl = hit.TryGetProperty("icon_url", out var icon) && icon.ValueKind == System.Text.Json.JsonValueKind.String
                    ? icon.GetString()
                    : null
            };
        }).Where(hit => !string.IsNullOrWhiteSpace(hit.ProjectId)).ToList();
    }

    private async Task<List<ModrinthVersionInfo>> GetModrinthVersionsAsync(string projectId, InstanceProfile profile)
    {
        var gameVersions = Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(new[] { profile.GameVersion }));
        var loader = GetModrinthLoader(profile);
        var query = string.IsNullOrWhiteSpace(loader) ? $"game_versions={gameVersions}" :
            $"game_versions={gameVersions}&loaders={Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(new[] { loader }))}";
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(projectId)}/version?{query}");
        request.Headers.UserAgent.ParseAdd("CIE-Launcher/0.1.0 (desktop launcher)");
        using var response = await ModrinthClient.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await System.Text.Json.JsonSerializer.DeserializeAsync<List<ModrinthVersionInfo>>(
            await response.Content.ReadAsStreamAsync(), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
    }

    private static string GetModrinthLoader(InstanceProfile profile) => profile.Loader.ToLowerInvariant() switch
    {
        "fabric" => "fabric", "forge" => "forge", "quilt" => "quilt", "neoforge" => "neoforge", _ => ""
    };

    private async Task<List<string>> ResolveDependencyNamesAsync(List<ModrinthDependencyInfo> dependencies)
    {
        var names = new List<string>();
        foreach (var dependency in dependencies)
        {
            if (string.IsNullOrWhiteSpace(dependency.ProjectId))
            {
                names.Add(dependency.FileName ?? dependency.VersionId ?? "指定版本前置");
                continue;
            }
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(dependency.ProjectId)}");
                request.Headers.UserAgent.ParseAdd("CIE-Launcher/0.1.0 (desktop launcher)");
                using var response = await ModrinthClient.SendAsync(request);
                response.EnsureSuccessStatusCode();
                using var project = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
                names.Add(project.RootElement.TryGetProperty("title", out var title) ? title.GetString() ?? dependency.ProjectId : dependency.ProjectId);
            }
            catch { names.Add(dependency.FileName ?? dependency.ProjectId); }
        }
        return names;
    }

    private async Task<int> InstallModrinthDependencyTreeAsync(ModrinthVersionInfo version, InstanceProfile profile, HashSet<string> visited, bool includeRequiredDependencies = true)
    {
        var identity = version.ProjectId ?? version.Id;
        if (string.IsNullOrWhiteSpace(identity) || !visited.Add(identity)) return 0;
        var count = 0;
        foreach (var dependency in includeRequiredDependencies ? version.Dependencies.Where(d => d.DependencyType == "required") : [])
        {
            ModrinthVersionInfo? dependencyVersion = null;
            if (!string.IsNullOrWhiteSpace(dependency.VersionId))
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.modrinth.com/v2/version/{Uri.EscapeDataString(dependency.VersionId)}");
                request.Headers.UserAgent.ParseAdd("CIE-Launcher/0.1.0 (desktop launcher)");
                using var response = await ModrinthClient.SendAsync(request); response.EnsureSuccessStatusCode();
                dependencyVersion = await System.Text.Json.JsonSerializer.DeserializeAsync<ModrinthVersionInfo>(
                    await response.Content.ReadAsStreamAsync(), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (dependencyVersion is not null && !IsVersionCompatible(dependencyVersion, profile))
                    throw new InvalidDataException($"前置 {dependency.FileName ?? dependency.ProjectId ?? dependency.VersionId} 没有适配此 Minecraft/加载器的版本。");
            }
            else if (!string.IsNullOrWhiteSpace(dependency.ProjectId))
                dependencyVersion = (await GetModrinthVersionsAsync(dependency.ProjectId, profile)).FirstOrDefault();
            if (dependencyVersion is null)
                throw new InvalidDataException($"无法找到必需前置：{dependency.FileName ?? dependency.ProjectId ?? dependency.VersionId ?? "未知"}。");
            count += await InstallModrinthDependencyTreeAsync(dependencyVersion, profile, visited, true);
        }
        var file = version.Files.FirstOrDefault(f => f.Primary) ?? version.Files.FirstOrDefault(f => f.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
        if (file is null || string.IsNullOrWhiteSpace(file.Url))
            throw new InvalidDataException($"Modrinth 版本 {version.VersionNumber} 没有可安装的 JAR 文件。");
        await DownloadModrinthJarAsync(file, Path.Combine(GameLaunchService.GetLaunchDirectory(profile), "mods"));
        return count + 1;
    }

    private static bool IsVersionCompatible(ModrinthVersionInfo version, InstanceProfile profile)
    {
        if (!version.GameVersions.Contains(profile.GameVersion, StringComparer.OrdinalIgnoreCase)) return false;
        var loader = GetModrinthLoader(profile);
        return string.IsNullOrEmpty(loader) || version.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase);
    }

    private static async Task DownloadModrinthJarAsync(ModrinthFileInfo file, string modsDirectory)
    {
        Directory.CreateDirectory(modsDirectory);
        if (!file.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Modrinth 返回了非 JAR 文件：{file.FileName}");
        var path = Path.Combine(modsDirectory, Path.GetFileName(file.FileName));
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        using var response = await http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        var temp = path + ".part";
        try
        {
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                await response.Content.CopyToAsync(output);
            var bytes = await File.ReadAllBytesAsync(temp);
            if (!string.IsNullOrWhiteSpace(file.Hashes?.Sha512)
                && !Convert.ToHexString(System.Security.Cryptography.SHA512.HashData(bytes)).Equals(file.Hashes.Sha512, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"模组文件 SHA-512 校验失败：{file.FileName}");
            if (!string.IsNullOrWhiteSpace(file.Hashes?.Sha1)
                && !Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes)).Equals(file.Hashes.Sha1, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"模组文件 SHA-1 校验失败：{file.FileName}");
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private async Task<McmodSearchHit?> FindMcmodEntryAsync(ModrinthProjectHit hit)
    {
        var queries = new[] { hit.EnglishTitle, hit.Slug, hit.Title }
            .Where(query => !string.IsNullOrWhiteSpace(query))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var query in queries)
        {
            try
            {
                var entries = await SearchMcmodEntriesAsync(query);
                var matched = entries
                    .Select(entry => (entry, score: Math.Max(
                        GetMcmodMatchScore(hit.EnglishTitle, new ModrinthProjectHit { Title = entry.EnglishTitle }),
                        GetMcmodMatchScore(hit.Slug, new ModrinthProjectHit { Title = entry.EnglishTitle }))))
                    .OrderByDescending(item => item.score)
                    .FirstOrDefault();
                if (matched.entry is not null) return matched.entry;
            }
            catch { }
        }
        return null;
    }

    private async Task InstallModrinthPackAsync(string archive)
    {
        GameStatusText.Text = "正在检查整合包…";
        try
        {
            using var zip = ZipFile.OpenRead(archive);
            var indexEntry = zip.GetEntry("modrinth.index.json");
            if (indexEntry is null)
            {
                if (zip.GetEntry("manifest.json") is { } curseForgeManifest)
                {
                    await InstallCurseForgePackAsync(zip, curseForgeManifest);
                    return;
                }
                throw new InvalidDataException("ZIP 中未找到 Modrinth 或 CurseForge 整合包清单。请选择正式导出的 .mrpack/.zip，或包含 manifest.json 的整合包。");
            }
            using var indexStream = indexEntry.Open();
            using var index = await System.Text.Json.JsonDocument.ParseAsync(indexStream);
            var root = index.RootElement;
            if (!root.TryGetProperty("game", out var game) || game.GetString() != "minecraft"
                || !root.TryGetProperty("dependencies", out var dependencies)
                || !dependencies.TryGetProperty("minecraft", out var mcValue))
                throw new InvalidDataException("整合包没有有效的 Minecraft 版本信息。");
            var gameVersion = mcValue.GetString() ?? throw new InvalidDataException("整合包的 Minecraft 版本为空。");
            if (_versions.Count == 0) await RefreshVersionsAsync();
            var metadata = _versions.FirstOrDefault(v => v.Id == gameVersion)
                ?? throw new InvalidDataException($"当前版本清单中找不到 Minecraft {gameVersion}。请先刷新版本清单后重试。");
            var loader = "原版";
            string? requestedLoaderVersion = null;
            if (dependencies.TryGetProperty("fabric-loader", out var fabricVersion))
            { loader = "Fabric"; requestedLoaderVersion = fabricVersion.GetString(); }
            else if (dependencies.TryGetProperty("forge", out var forgeVersion))
            {
                loader = "Forge";
                requestedLoaderVersion = forgeVersion.GetString();
                var prefix = gameVersion + "-";
                if (requestedLoaderVersion?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true)
                    requestedLoaderVersion = requestedLoaderVersion[prefix.Length..];
            }
            else if (dependencies.TryGetProperty("quilt-loader", out _) || dependencies.TryGetProperty("neoforge", out _))
                throw new InvalidDataException("此整合包使用 Quilt 或 NeoForge；当前版本的 CIE 仅可自动安装原版、Fabric、Forge 整合包。暂未更改本机文件。");

            var packName = root.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
            var instanceKey = $"pack-{Guid.NewGuid():N}";
            var packProgress = new Progress<InstallProgress>(p => GameStatusText.Text = $"安装整合包：{p.Message}");
            var installedLoader = await _installer.InstallAsync(gameVersion, metadata.Url, packProgress, loader, instanceKey, requestedLoaderVersion, _installRoot);
            var profile = _catalog.RegisterLocal(gameVersion, loader, installedLoader, instanceKey, _installRoot);
            if (!string.IsNullOrWhiteSpace(packName)) profile.CustomName = packName.Trim();

            var instanceRoot = profile.BaseDirectory;
            var overridesPrefix = root.TryGetProperty("overrides", out var overridesElement) ? overridesElement.GetString() ?? "overrides" : "overrides";
            foreach (var entry in zip.Entries.Where(z => z.FullName.StartsWith(overridesPrefix.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase)))
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var relative = entry.FullName[(overridesPrefix.TrimEnd('/').Length + 1)..];
                var destination = SafePackPath(instanceRoot, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using var source = entry.Open();
                await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                await source.CopyToAsync(output);
            }

            var requiredFiles = 0;
            if (root.TryGetProperty("files", out var packFiles) && packFiles.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                foreach (var file in packFiles.EnumerateArray())
                {
                    if (file.TryGetProperty("env", out var environment) && environment.ValueKind == System.Text.Json.JsonValueKind.Object
                        && environment.TryGetProperty("client", out var clientEnvironment)
                        && (clientEnvironment.GetString() == "unsupported" || clientEnvironment.GetString() == "optional"))
                        continue;
                    if (!file.TryGetProperty("path", out var pathElement) || !file.TryGetProperty("downloads", out var urls)
                        || urls.ValueKind != System.Text.Json.JsonValueKind.Array || urls.GetArrayLength() == 0)
                        throw new InvalidDataException("整合包有无法自动下载的模组文件；未能完整安装。请尝试使用 Modrinth 导出的完整 .mrpack。");
                    var relative = pathElement.GetString() ?? throw new InvalidDataException("整合包中的文件路径为空。");
                    var destination = SafePackPath(instanceRoot, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    Exception? lastError = null;
                    foreach (var url in urls.EnumerateArray())
                    {
                        try
                        {
                            using var response = await http.GetAsync(url.GetString(), HttpCompletionOption.ResponseHeadersRead);
                            response.EnsureSuccessStatusCode();
                            var bytes = await response.Content.ReadAsByteArrayAsync();
                            if (file.TryGetProperty("hashes", out var hashes) && hashes.TryGetProperty("sha512", out var hash))
                            {
                                var actual = Convert.ToHexString(System.Security.Cryptography.SHA512.HashData(bytes)).ToLowerInvariant();
                                if (!actual.Equals(hash.GetString(), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"文件校验失败：{Path.GetFileName(relative)}");
                            }
                            await File.WriteAllBytesAsync(destination, bytes); lastError = null; requiredFiles++; break;
                        }
                        catch (Exception ex) { lastError = ex; }
                    }
                    if (lastError is not null) throw new InvalidDataException($"无法下载整合包文件 {Path.GetFileName(relative)}：{lastError.Message}", lastError);
                }
            }
            _catalog.Save(_catalog.Load().Select(p => p.Id == profile.Id ? profile : p));
            LoadInstances();
            GameStatusText.Text = $"整合包“{profile.DisplayName}”已安装（Minecraft {gameVersion}，{loader}，下载 {requiredFiles} 个文件）。";
        }
        catch (Exception ex)
        {
            DiagnosticLogger.WriteError("整合包导入失败", ex.ToString());
            GameStatusText.Text = $"整合包安装失败：{ex.Message}";
            ShowDiagnosticsPopup(null, ex);
        }
    }

    private async Task InstallCurseForgePackAsync(ZipArchive zip, ZipArchiveEntry manifestEntry)
    {
        using var stream = manifestEntry.Open();
        using var manifest = await System.Text.Json.JsonDocument.ParseAsync(stream);
        var root = manifest.RootElement;
        var gameVersion = root.GetProperty("minecraft").GetProperty("version").GetString();
        if (string.IsNullOrWhiteSpace(gameVersion)) throw new InvalidDataException("CurseForge 清单没有 Minecraft 版本号。");
        var loader = "原版";
        string? loaderVersion = null;
        if (root.GetProperty("minecraft").TryGetProperty("modLoaders", out var modLoaders))
        {
            foreach (var modLoader in modLoaders.EnumerateArray())
            {
                var id = modLoader.TryGetProperty("id", out var idValue) ? idValue.GetString() ?? "" : "";
                if (id.StartsWith("fabric-", StringComparison.OrdinalIgnoreCase)) { loader = "Fabric"; loaderVersion = id[7..]; break; }
                if (id.StartsWith("forge-", StringComparison.OrdinalIgnoreCase)) { loader = "Forge"; loaderVersion = id[6..]; break; }
                if (id.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase) || id.StartsWith("quilt-", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"目前不能自动安装 {id.Split('-')[0]} 整合包；尚未修改本机文件。");
            }
        }

        var requiredCount = root.TryGetProperty("files", out var files) && files.ValueKind == System.Text.Json.JsonValueKind.Array
            ? files.EnumerateArray().Count(file => !file.TryGetProperty("required", out var required) || required.GetBoolean())
            : 0;
        var bundledMods = zip.Entries.Where(entry => entry.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
            && entry.FullName.Replace('\\', '/').Split('/').Any(part => part.Equals("mods", StringComparison.OrdinalIgnoreCase))).ToList();
        if (requiredCount > bundledMods.Count)
            throw new InvalidDataException($"此 CurseForge ZIP 只包含 {requiredCount} 个模组的下载清单，但压缩包内没有完整包含这些 JAR。为保护文件未开始安装。请使用包含实际 mods 文件夹的 ZIP，或下载 Modrinth 格式的 .mrpack。CIE 不会绕过 CurseForge 官方 API 的授权限制。");

        if (_versions.Count == 0) await RefreshVersionsAsync();
        var metadata = _versions.FirstOrDefault(version => version.Id == gameVersion)
            ?? throw new InvalidDataException($"找不到 Minecraft {gameVersion} 的版本信息，请刷新版本清单后重试。");
        var packName = root.TryGetProperty("name", out var name) ? name.GetString() : null;
        var instanceKey = $"curseforge-{Guid.NewGuid():N}";
        var progress = new Progress<InstallProgress>(state => GameStatusText.Text = $"安装整合包：{state.Message}");
        var installedLoader = await _installer.InstallAsync(gameVersion, metadata.Url, progress, loader, instanceKey, loaderVersion, _installRoot);
        var profile = _catalog.RegisterLocal(gameVersion, loader, installedLoader, instanceKey, _installRoot);
        if (!string.IsNullOrWhiteSpace(packName)) profile.CustomName = packName.Trim();

        var overridesPrefix = root.TryGetProperty("overrides", out var overrides) ? overrides.GetString() ?? "overrides" : "overrides";
        await CopyPackPrefixAsync(zip, overridesPrefix, profile.BaseDirectory);
        foreach (var entry in bundledMods)
        {
            var normalized = entry.FullName.Replace('\\', '/');
            var modIndex = normalized.LastIndexOf("mods/", StringComparison.OrdinalIgnoreCase);
            var relative = normalized[(modIndex + 5)..];
            if (relative.Length == 0) continue;
            var destination = SafePackPath(Path.Combine(profile.BaseDirectory, "mods"), relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var input = entry.Open();
            await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            await input.CopyToAsync(output);
        }
        _catalog.Save(_catalog.Load().Select(item => item.Id == profile.Id ? profile : item));
        LoadInstances();
        GameStatusText.Text = $"整合包“{profile.DisplayName}”已安装（Minecraft {gameVersion}，{loader}，模组 {bundledMods.Count} 个）。";
    }

    private static async Task CopyPackPrefixAsync(ZipArchive zip, string prefix, string destinationRoot)
    {
        var normalizedPrefix = prefix.Trim('/', '\\');
        foreach (var entry in zip.Entries.Where(item => item.FullName.Replace('\\', '/').StartsWith(normalizedPrefix + "/", StringComparison.OrdinalIgnoreCase)))
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var normalized = entry.FullName.Replace('\\', '/');
            var relative = normalized[(normalizedPrefix.Length + 1)..];
            var destination = SafePackPath(destinationRoot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var source = entry.Open();
            await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            await source.CopyToAsync(output);
        }
    }

    private static string SafePackPath(string root, string relative)
    {
        var normalized = relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(root, normalized));
        if (!fullPath.StartsWith(fullRoot, GamePlatform.Paths))
            throw new InvalidDataException("整合包包含越界文件路径，已停止安装。");
        return fullPath;
    }

}

internal sealed record ModEntry(string Path, string Name, string ModVersion, bool Enabled, string Compatibility, string? ModrinthProjectId,
    string ModId, string[] Dependencies, string[] LoadAfter, string[] LoadBefore)
{
    public string? IconUrl { get; set; }
    public string UpdateStatus { get; set; } = string.IsNullOrWhiteSpace(ModrinthProjectId) ? "手动检查" : "待检查";
    public string DependencyStatus { get; set; } = "待检查";
    public string LoadOrderStatus { get; set; } = "待检查";
    public string EnabledLabel => Enabled ? "已启用" : "已关闭";
    public string ToggleLabel => Enabled ? "关闭" : "启用";
    public string Summary => $"{ModId} · {ModVersion}{Environment.NewLine}{Compatibility} · {DependencyStatus} · {LoadOrderStatus}";
}

internal sealed class ModrinthProjectHit
{
    public string ProjectId { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
    public string EnglishTitle { get; set; } = "";
    public string Description { get; set; } = "";
    public string Author { get; set; } = "";
    public string Downloads { get; set; } = "";
    [JsonPropertyName("icon_url")]
    public string? IconUrl { get; set; }
    public string? WikiUrl { get; set; }
    public string? DownloadUrl { get; set; }
}

internal sealed record McmodSearchHit(string ChineseTitle, string EnglishTitle, string WikiUrl, string DownloadUrl);

internal sealed class ModrinthVersionInfo
{
    public string Id { get; set; } = "";
    [JsonPropertyName("project_id")]
    public string? ProjectId { get; set; }
    public string Name { get; set; } = "";
    [JsonPropertyName("version_number")]
    public string VersionNumber { get; set; } = "";
    [JsonPropertyName("game_versions")]
    public List<string> GameVersions { get; set; } = [];
    public List<string> Loaders { get; set; } = [];
    public List<ModrinthDependencyInfo> Dependencies { get; set; } = [];
    public List<ModrinthFileInfo> Files { get; set; } = [];
}

internal sealed class ModrinthDependencyInfo
{
    [JsonPropertyName("version_id")]
    public string? VersionId { get; set; }
    [JsonPropertyName("project_id")]
    public string? ProjectId { get; set; }
    [JsonPropertyName("file_name")]
    public string? FileName { get; set; }
    [JsonPropertyName("dependency_type")]
    public string DependencyType { get; set; } = "";
}

internal sealed class ModrinthFileInfo
{
    public string Url { get; set; } = "";
    [JsonPropertyName("filename")]
    public string FileName { get; set; } = "";
    public bool Primary { get; set; }
    public ModrinthHashes? Hashes { get; set; } = new();
}

internal sealed class ModrinthHashes
{
    public string? Sha1 { get; set; }
    public string? Sha512 { get; set; }
}

