using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Net.Http;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace CIE;

public sealed record InstallProgress(string Message, int Percent);

internal sealed partial class MinecraftInstaller
{
    private const string RuntimeIndexUrl = "https://launchermeta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
    };
    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CIE", "instances");
    private static readonly HttpClient InstallerClient = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DownloadPathLocks = new(StringComparer.OrdinalIgnoreCase);

    public async Task<string> InstallAsync(string versionId, string metadataUrl, IProgress<InstallProgress> progress, string loader = "原版", string? instanceKey = null, string? requestedLoaderVersion = null, string? installRoot = null, CancellationToken cancellationToken = default)
    {
        progress.Report(new("读取版本信息…", 1));
        using var metadataResponse = await DownloadSource.GetSuccessfulResponseAsync(Client, metadataUrl);
        var metadataJson = await metadataResponse.Content.ReadAsStringAsync();
        var metadata = System.Text.Json.JsonSerializer.Deserialize<VersionDetails>(metadataJson, JsonOptions)
            ?? throw new InvalidDataException("Minecraft 版本 JSON 为空。");
        var id = SafeName(string.IsNullOrWhiteSpace(metadata.Id) ? versionId : metadata.Id);
        var fabric = loader == "Fabric" ? await ResolveFabricProfileAsync(id, requestedLoaderVersion, progress) : null;
        var instance = Path.Combine(installRoot ?? Root, SafeName(instanceKey ?? versionId));
        var versionDirectory = Path.Combine(instance, "versions", id);
        var librariesDirectory = Path.Combine(instance, "libraries");
        var nativesDirectory = Path.Combine(instance, "natives", id);
        Directory.CreateDirectory(versionDirectory);
        Directory.CreateDirectory(librariesDirectory);
        Directory.CreateDirectory(nativesDirectory);
        await File.WriteAllTextAsync(Path.Combine(versionDirectory, id + ".json"), metadataJson);

        var downloads = new List<DownloadTask>();
        if (metadata.Downloads?.Client is not { Url.Length: > 0 } client)
            throw new InvalidDataException($"版本 {versionId} 没有客户端文件下载地址。");
        downloads.Add(new(client.Url, Path.Combine(versionDirectory, id + ".jar"), client.Sha1));
        var nativeJars = new List<string>();
        CollectLibraries(metadata, librariesDirectory, downloads, nativeJars);

        if (metadata.AssetIndex is { Url.Length: > 0 } assetIndex)
            downloads.Add(new(assetIndex.Url, Path.Combine(instance, "assets", "indexes", SafeName(assetIndex.Id) + ".json"), assetIndex.Sha1));
        await DownloadManyAsync(downloads, "下载客户端与库文件", 2, 48, progress);
        foreach (var jar in nativeJars) ExtractNatives(jar, nativesDirectory);

        if (metadata.AssetIndex is { } index)
        {
            progress.Report(new("读取资源索引…", 49));
            var indexPath = Path.Combine(instance, "assets", "indexes", SafeName(index.Id) + ".json");
            var parsedIndex = await ReadJsonAsync<AssetIndex>(indexPath);
            var assets = parsedIndex.Objects.Values.Where(x => x.Hash.Length >= 2)
                .Select(x => new DownloadTask($"https://resources.download.minecraft.net/{x.Hash[..2]}/{x.Hash}",
                    Path.Combine(instance, "assets", "objects", x.Hash[..2], x.Hash), x.Hash)).ToList();
            await DownloadManyAsync(assets, "下载游戏资源", 50, 84, progress);
        }

        var component = metadata.JavaVersion?.Component;
        if (string.IsNullOrWhiteSpace(component)) component = InferRuntime(id);
        var javaPath = await InstallRuntimeAsync(instance, component, metadata.JavaVersion?.MajorVersion, progress, GamePlatform.NeedsIntel(id), cancellationToken);
        var loaderVersion = "";
        if (fabric != null)
        {
            await InstallFabricProfileAsync(instance, fabric, progress);
            loaderVersion = fabric.LoaderVersion;
        }
        else if (loader == "Forge") loaderVersion = await InstallForgeAsync(instance, id, javaPath, progress, requestedLoaderVersion);
        await File.WriteAllTextAsync(Path.Combine(instance, "installed.txt"), $"{id}\nJava runtime: {component}\nLoader: {loader} {loaderVersion}\n");
        progress.Report(new($"Minecraft {id}（{loader} {loaderVersion}）安装完成，已匹配所需 Java。", 100));
        return loaderVersion;
    }

    private static void CollectLibraries(VersionDetails metadata, string librariesDirectory, List<DownloadTask> downloads, List<string> nativeJars)
    {
        foreach (var library in metadata.Libraries)
        {
            if (!IsAllowed(library)) continue;
            if (library.Downloads?.Artifact is { Url.Length: > 0 } artifact)
                downloads.Add(new(artifact.Url, SafeCombine(librariesDirectory, artifact.Path ?? CoordinatePath(library.Name)), artifact.Sha1));
            var classifierKey = GetNativeClassifier(library);
            if (classifierKey is not null && library.Downloads?.Classifiers?.TryGetValue(classifierKey, out var native) == true)
            {
                var nativePath = SafeCombine(librariesDirectory, native.Path ?? CoordinatePath(library.Name));
                downloads.Add(new(native.Url, nativePath, native.Sha1));
                nativeJars.Add(nativePath);
            }
        }
    }

    internal async Task PrepareImportedLibrariesAsync(InstanceProfile profile, IProgress<InstallProgress> progress, CancellationToken cancellationToken = default)
    {
        // Imported instances can lack the native libraries for the current desktop.
        var current = profile.VersionJsonPath;
        var downloads = new List<DownloadTask>();
        for (int depth = 0; depth < 8 && File.Exists(current); depth++)
        {
            var metadata = await ReadJsonAsync<VersionDetails>(current);
            CollectLibraries(metadata, Path.Combine(profile.BaseDirectory, "libraries"), downloads, []);
            if (string.IsNullOrEmpty(metadata.InheritsFrom)) break;
            var parent = SafeName(metadata.InheritsFrom);
            current = Path.Combine(profile.BaseDirectory, "versions", parent, parent + ".json");
        }
        await DownloadManyAsync(downloads.Where(d => !File.Exists(d.Path)).ToList(), "补全导入版本的本机运行库", 0, 50, progress, cancellationToken);
    }

    public async Task<string> EnsureJavaRuntimeAsync(InstanceProfile profile, IProgress<InstallProgress> progress, CancellationToken cancellationToken = default)
    {
        string? component = null;
        int? major = null;
        var path = profile.VersionJsonPath;
        for (var depth = 0; depth < 8 && File.Exists(path); depth++)
        {
            using var document = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path));
            var root = document.RootElement;
            if (root.TryGetProperty("javaVersion", out var java) && java.ValueKind == System.Text.Json.JsonValueKind.Object
                && java.TryGetProperty("component", out var componentValue))
            {
                component = componentValue.GetString();
                if (java.TryGetProperty("majorVersion", out var value) && value.TryGetInt32(out var number)) major = number;
                if (!string.IsNullOrWhiteSpace(component)) break;
            }
            if (!root.TryGetProperty("inheritsFrom", out var parent)) break;
            var parentId = parent.GetString() ?? "";
            path = Path.Combine(profile.BaseDirectory, "versions", parentId, parentId + ".json");
        }
        component ??= InferRuntime(profile.GameVersion);
        return await InstallRuntimeAsync(profile.GameDirectory, component, major, progress, GamePlatform.NeedsIntel(profile.GameVersion), cancellationToken);
    }


    private async Task<string> InstallForgeAsync(string instance, string gameVersion, string java, IProgress<InstallProgress> progress, string? requestedVersion = null)
    {
        progress.Report(new("查找 Forge 推荐版本…", 86));
        using var response = await DownloadSource.GetSuccessfulResponseAsync(InstallerClient, "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json");
        using var promotions = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        if (!promotions.RootElement.TryGetProperty("promos", out var promoMap))
            throw new InvalidDataException("Forge 推荐版本清单格式无效。");
        var builds = new List<string>();
        if (!string.IsNullOrWhiteSpace(requestedVersion))
        {
            if (!Regex.IsMatch(requestedVersion, "^[0-9A-Za-z.+_-]+$")) throw new InvalidDataException("整合包声明的 Forge 版本格式无效。");
            builds.Add(requestedVersion);
        }
        else
        {
            var promoKey = gameVersion + "-recommended";
            if (promoMap.TryGetProperty(promoKey, out var recommended)) builds.Add(recommended.GetString() ?? "");
            if (promoMap.TryGetProperty(gameVersion + "-latest", out var latest)) builds.Add(latest.GetString() ?? "");
            builds = builds.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (builds.Count == 0)
                throw new InvalidDataException($"Forge 尚未为 Minecraft {gameVersion} 发布推荐版本。");
        }
        string build = "";
        string installerJar = "";
        Exception? downloadFailure = null;
        foreach (var candidateBuild in builds)
        {
            var coordinate = $"{gameVersion}-{candidateBuild}";
            var candidateJar = Path.Combine(instance, "installer-cache", $"forge-{coordinate}-installer.jar");
            try
            {
                await DownloadOneAsync(new DownloadTask(
                    $"https://maven.minecraftforge.net/net/minecraftforge/forge/{coordinate}/forge-{coordinate}-installer.jar",
                    candidateJar, null));
                build = candidateBuild;
                installerJar = candidateJar;
                break;
            }
            catch (HttpRequestException ex) { downloadFailure = ex; }
        }
        if (installerJar.Length == 0)
            throw new InvalidDataException($"Forge 安装器下载失败。尝试版本：{string.Join("、", builds)}。{downloadFailure?.Message}", downloadFailure);
        var launcherProfiles = Path.Combine(instance, "launcher_profiles.json");
        if (!File.Exists(launcherProfiles)) await File.WriteAllTextAsync(launcherProfiles, "{\"profiles\":{}}");
        await RunInstallerAsync(java, installerJar, ["--installClient", instance], instance);
        progress.Report(new($"Forge {build} 已安装到独立实例。", 97));
        return build;
    }

    private static async Task RunInstallerAsync(string java, string installerJar, IEnumerable<string> arguments, string workingDirectory)
    {
        if (!File.Exists(java)) throw new FileNotFoundException("找不到此游戏版本专用的 Java。", java);
        var argumentList = arguments.ToList();
        var start = new System.Diagnostics.ProcessStartInfo(java)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-jar");
        start.ArgumentList.Add(installerJar);
        foreach (var arg in argumentList) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)
            ?? throw new InvalidOperationException("无法启动 Mod Loader 安装器。");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await stdoutTask;
        var errorOutput = await stderrTask;
        var log = $"时间：{DateTimeOffset.Now:O}\r\nJava：{java}\r\n安装器：{installerJar}\r\n参数：{string.Join(" ", argumentList)}\r\n退出代码：{process.ExitCode}\r\n\r\n--- 标准输出 ---\r\n{output}\r\n--- 错误输出 ---\r\n{errorOutput}";
        var logPath = Path.Combine(workingDirectory, "installer-cache", "last-loader-install.log");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        await File.WriteAllTextAsync(logPath, log);
        if (process.ExitCode != 0)
        {
            DiagnosticLogger.WriteError("Mod Loader 安装器", log);
            var tail = string.Join(Environment.NewLine, (output + Environment.NewLine + errorOutput).Split(Environment.NewLine).TakeLast(15));
            throw new InvalidOperationException($"Mod Loader 安装器失败（代码 {process.ExitCode}）。详细日志：{logPath}{(string.IsNullOrWhiteSpace(tail) ? "" : Environment.NewLine + tail)}");
        }
    }

    private static async Task<string> InstallRuntimeAsync(string instance, string component, int? major, IProgress<InstallProgress> progress, bool intel, CancellationToken ct)
    {
        SafeName(component);
        var runtimeDirectory = JavaRuntimeFinder.Cache(instance, component, intel);
        var existing = await Task.Run(() => JavaRuntimeFinder.Find(instance, component, major ?? JavaRuntimeFinder.Major(component), intel), ct);
        if (existing != null) { progress.Report(new($"使用已有 Java：{existing}", 96)); return existing; }
        return await DownloadRuntimeAsync(runtimeDirectory, component, progress, intel, ct);
    }

    internal static async Task<string> DownloadRuntimeAsync(string runtimeDirectory, string component, IProgress<InstallProgress> progress, bool intel, CancellationToken ct)
    {
        Directory.CreateDirectory(runtimeDirectory);
        using var installLock = await LockRuntimeAsync(Path.Combine(runtimeDirectory, ".install-lock"), progress, ct);
        var javaPath = GamePlatform.Java(GamePlatform.Home(runtimeDirectory));
        var marker = Path.Combine(runtimeDirectory, ".complete");
        if (File.Exists(marker) && JavaRuntimeFinder.IsRunnable(javaPath) && JavaRuntimeFinder.HasVm(GamePlatform.Home(runtimeDirectory))
            && await File.ReadAllTextAsync(marker) == component) return javaPath;
        progress.Report(new("获取 Java 运行时清单…", 85));
        using var runtimeIndex = await RuntimeJsonAsync<System.Text.Json.JsonDocument>(RuntimeIndexUrl, progress, ct);
        var platformKey = GamePlatform.RuntimeKey(intel);
        if (runtimeIndex.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object
            || !runtimeIndex.RootElement.TryGetProperty(platformKey, out var platform)
            || platform.ValueKind != System.Text.Json.JsonValueKind.Object
            || !platform.TryGetProperty(component, out var runtimeVersions))
            throw new InvalidDataException($"Mojang 的 Java 清单中没有 {platformKey} / {component}。");
        System.Text.Json.JsonElement selected = default;
        if (runtimeVersions.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            selected = runtimeVersions.EnumerateArray().FirstOrDefault(item =>
                item.ValueKind == System.Text.Json.JsonValueKind.Object
                && item.TryGetProperty("manifest", out var manifest)
                && manifest.ValueKind == System.Text.Json.JsonValueKind.Object
                && manifest.TryGetProperty("url", out var url)
                && url.ValueKind == System.Text.Json.JsonValueKind.String);
        }
        else if (runtimeVersions.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            selected = runtimeVersions;
        }
        if (selected.ValueKind != System.Text.Json.JsonValueKind.Object
            || !selected.TryGetProperty("manifest", out var manifestInfo)
            || manifestInfo.ValueKind != System.Text.Json.JsonValueKind.Object
            || !manifestInfo.TryGetProperty("url", out var manifestUrl)
            || manifestUrl.ValueKind != System.Text.Json.JsonValueKind.String)
            throw new InvalidDataException($"Mojang 没有提供 {platformKey} 的 {component} Java 下载清单。");

        var runtime = await RuntimeJsonAsync<RuntimeManifest>(manifestUrl.GetString()!, progress, ct);
        var files = runtime.Files ?? [];
        var runtimeDownloads = new List<DownloadTask>();
        foreach (var (relative, file) in files)
        {
            var destination = SafeCombine(runtimeDirectory, relative);
            if (file.Type == "directory") { Directory.CreateDirectory(destination); continue; }
            if (file.Type == "file" && file.Downloads?.Raw is { Url.Length: > 0 } raw)
                runtimeDownloads.Add(new(raw.Url, destination, raw.Sha1));
        }
        await DownloadManyAsync(runtimeDownloads, $"安装 Java（{component}）", 86, 98, progress, ct, true);
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            foreach (var (relative, file) in files)
            {
                var destination = SafeCombine(runtimeDirectory, relative);
                if (file.Type == "file" && file.Executable)
                    File.SetUnixFileMode(destination, File.GetUnixFileMode(destination) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                if (file.Type == "link" && file.Target is { Length: > 0 } target)
                {
                    SafeCombine(runtimeDirectory, Path.Combine(Path.GetDirectoryName(relative) ?? "", target));
                    var link = new FileInfo(destination);
                    if (link.LinkTarget == target) continue;
                    File.CreateSymbolicLink(destination, target);
                }
            }
        }
        if (!JavaRuntimeFinder.IsRunnable(javaPath) || !JavaRuntimeFinder.HasVm(GamePlatform.Home(runtimeDirectory)))
            throw new InvalidDataException($"Java 运行库不完整或无法执行，请检查安装位置的执行权限。{javaPath}");
        await File.WriteAllTextAsync(marker, component);
        return javaPath;
    }

    private static async Task<FileStream> LockRuntimeAsync(string path, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var wait = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 11 or 32 or 33 or 35 && wait.Elapsed < TimeSpan.FromMinutes(15))
            {
                progress.Report(new($"另一个安装任务正在准备 Java，已等待 {(int)wait.Elapsed.TotalSeconds} 秒。", 85));
                await Task.Delay(1000, ct);
            }
        }
    }

    private static async Task<T> RuntimeJsonAsync<T>(string url, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var candidate in DownloadSource.GetCandidates(url, allowFallback: true))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            progress.Report(new($"正在获取 Java 清单 · {new Uri(candidate).Host}", 85));
            try
            {
                using var response = await Client.GetAsync(candidate, timeout.Token);
                response.EnsureSuccessStatusCode();
                var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token);
                return System.Text.Json.JsonSerializer.Deserialize<T>(bytes, JsonOptions)
                    ?? throw new InvalidDataException("Java 清单为空。");
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidDataException)
            {
                ct.ThrowIfCancellationRequested();
                last = ex;
            }
        }
        throw new IOException("获取 Java 清单失败，请检查网络后重试。", last);
    }

    private static async Task DownloadManyAsync(List<DownloadTask> tasks, string phase, int start, int end,
        IProgress<InstallProgress> progress, CancellationToken ct = default, bool runtime = false)
    {
        if (tasks.Count == 0) { progress.Report(new(phase, end)); return; }
        var completed = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = runtime ? 6 : 16, CancellationToken = ct };
        await Parallel.ForEachAsync(tasks, options, async (task, token) =>
        {
            void Report(string detail)
            {
                var n = Volatile.Read(ref completed);
                progress.Report(new($"{phase}（{n}/{tasks.Count}）{detail}", start + (end - start) * n / tasks.Count));
            }
            await DownloadOneAsync(task, token, runtime ? Report : null);
            Interlocked.Increment(ref completed);
            Report("");
        });
    }

    private static async Task DownloadOneAsync(DownloadTask task, CancellationToken ct = default, Action<string>? report = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(task.Path)!);
        var pathLock = DownloadPathLocks.GetOrAdd(Path.GetFullPath(task.Path), static _ => new SemaphoreSlim(1, 1));
        await pathLock.WaitAsync(ct);
        var temp = task.Path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            if (File.Exists(task.Path) && await VerifySha1Async(task.Path, task.Sha1)) return;
            var failures = new List<string>();
            var candidates = DownloadSource.GetCandidates(task.Url, allowFallback: true);
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                foreach (var candidate in candidates)
                {
                    ct.ThrowIfCancellationRequested();
                    var file = Path.GetFileName(task.Path);
                    try
                    {
                        if (failures.Count != 0) report?.Invoke($"重试 {file} · {new Uri(candidate).Host}");
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeout.CancelAfter(TimeSpan.FromSeconds(30));
                        using var response = await Client.GetAsync(candidate, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                        response.EnsureSuccessStatusCode();
                        await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                        {
                            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                            var size = response.Content.Headers.ContentLength;
                            var timer = Stopwatch.StartNew();
                            var buffer = new byte[81920];
                            while (true)
                            {
                                // ResponseHeadersRead leaves the body outside HttpClient.Timeout.
                                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                                var count = await input.ReadAsync(buffer, timeout.Token);
                                if (count == 0) break;
                                await output.WriteAsync(buffer.AsMemory(0, count), ct);
                                if (report != null && timer.ElapsedMilliseconds >= 500)
                                {
                                    var total = size.HasValue ? $" / {size.Value / 1048576d:F1}" : "";
                                    report($"{file} · {output.Position / 1048576d:F1}{total} MB");
                                    timer.Restart();
                                }
                            }
                        }
                        if (!string.IsNullOrWhiteSpace(task.Sha1))
                        {
                            await using var check = File.OpenRead(temp);
                            var actual = Convert.ToHexString(await System.Security.Cryptography.SHA1.HashDataAsync(check, ct));
                            if (!actual.Equals(task.Sha1, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException($"SHA-1 校验不匹配（期望 {task.Sha1}，实际 {actual}，地址 {response.RequestMessage?.RequestUri}）。");
                        }
                        File.Move(temp, task.Path, true);
                        return;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or OperationCanceledException)
                    {
                        ct.ThrowIfCancellationRequested();
                        var detail = ex is OperationCanceledException ? "30 秒内未收到数据" : ex.Message;
                        failures.Add($"来源 {candidate}（第 {attempt} 次）：{detail}");
                    }
                }
            }
            throw new InvalidDataException($"文件下载失败：{task.Path}。{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            finally { pathLock.Release(); }
        }
    }

    private static async Task<bool> VerifySha1Async(string path, string? expected)
    {
        if (string.IsNullOrWhiteSpace(expected)) return true;
        await using var stream = File.OpenRead(path);
        var hash = await System.Security.Cryptography.SHA1.HashDataAsync(stream);
        return Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<T> ReadJsonAsync<T>(string path)
    {
        await using var stream = File.OpenRead(path);
        return await System.Text.Json.JsonSerializer.DeserializeAsync<T>(stream, JsonOptions)
            ?? throw new InvalidDataException("资源索引内容无效。");
    }

    private static bool IsAllowed(Library library)
    {
        if (library.Rules is not { Count: > 0 } rules) return true;
        var allowed = false;
        foreach (var rule in rules)
        {
            if (rule.Os?.Name is { Length: > 0 } os && os != GamePlatform.Os) continue;
            allowed = rule.Action == "allow";
        }
        return allowed;
    }

    private static string? GetNativeClassifier(Library library)
    {
        if (library.Natives?.TryGetValue(GamePlatform.Os, out var value) != true || string.IsNullOrEmpty(value)) return null;
        var classifier = value.Replace("${arch}", Environment.Is64BitProcess ? "64" : "32");
        if (library.Downloads?.Classifiers?.ContainsKey(classifier) == true) return classifier;
        return library.Downloads?.Classifiers?.ContainsKey(GamePlatform.NativeClassifier) == true ? GamePlatform.NativeClassifier : null;
    }

    private static void ExtractNatives(string jar, string destination)
    {
        using var archive = System.IO.Compression.ZipFile.OpenRead(jar);
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase)) continue;
            var path = Path.GetFullPath(Path.Combine(destination, entry.FullName));
            if (!path.StartsWith(root, GamePlatform.Paths)) throw new InvalidDataException("原生库压缩包路径无效。");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!entry.FullName.EndsWith('/')) entry.ExtractToFile(path, true);
        }
    }

    private static string InferRuntime(string version)
    {
        var parts = version.Split('.', '-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1 && int.TryParse(parts[1], out var minor))
            return minor <= 16 ? "jre-legacy" : minor == 17 ? "java-runtime-alpha" : minor <= 20 ? "java-runtime-gamma" : "java-runtime-delta";
        return "java-runtime-gamma";
    }

    private static string CoordinatePath(string coordinate)
    {
        var parts = coordinate.Split(':');
        if (parts.Length < 3) throw new InvalidDataException($"库坐标无效：{coordinate}");
        return Path.Combine(parts[0].Replace('.', Path.DirectorySeparatorChar), parts[1], parts[2], $"{parts[1]}-{parts[2]}.jar");
    }

    private static string SafeName(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || value.Contains('/') || value.Contains('\\') || value is "." or "..")
            throw new InvalidDataException("版本名称不安全。");
        return value;
    }

    private static string SafeCombine(string root, string relative)
    {
        var fullRoot = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(fullRoot, GamePlatform.Paths)) throw new InvalidDataException("下载清单含有越界路径。");
        return path;
    }

    private sealed record DownloadTask(string Url, string Path, string? Sha1);
    private sealed class VersionDetails { public string? InheritsFrom { get; set; } public string Id { get; set; } = ""; public VersionDownloads? Downloads { get; set; } public List<Library> Libraries { get; set; } = []; public AssetIndexInfo? AssetIndex { get; set; } public JavaVersion? JavaVersion { get; set; } }
    private sealed class VersionDownloads { public Artifact? Client { get; set; } }
    private sealed class Artifact { public string Url { get; set; } = ""; public string? Sha1 { get; set; } public string? Path { get; set; } }
    private sealed class AssetIndexInfo { public string Id { get; set; } = ""; public string Url { get; set; } = ""; public string? Sha1 { get; set; } }
    private sealed class JavaVersion { public int? MajorVersion { get; set; } public string? Component { get; set; } }
    private sealed class Library { public string Name { get; set; } = ""; public List<Rule>? Rules { get; set; } public Dictionary<string,string>? Natives { get; set; } public LibraryDownloads? Downloads { get; set; } }
    private sealed class Rule { public string Action { get; set; } = ""; public OsRule? Os { get; set; } }
    private sealed class OsRule { public string? Name { get; set; } }
    private sealed class LibraryDownloads { public Artifact? Artifact { get; set; } public Dictionary<string,Artifact>? Classifiers { get; set; } }
    private sealed class AssetIndex { public Dictionary<string,AssetObject> Objects { get; set; } = []; }
    private sealed class AssetObject { public string Hash { get; set; } = ""; }
    private sealed class RuntimeManifest { public Dictionary<string,RuntimeFile>? Files { get; set; } }
    private sealed class RuntimeFile { public string Type { get; set; } = ""; public string? Target { get; set; } public bool Executable { get; set; } public RuntimeDownloads? Downloads { get; set; } }
    private sealed class RuntimeDownloads { public Artifact? Raw { get; set; } }
}
