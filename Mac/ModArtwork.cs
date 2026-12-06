using System.IO.Compression;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace CIE;

internal static class ModArtwork
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly SemaphoreSlim Readers = new(4);
    private static readonly Dictionary<string, Bitmap> Cache = new();
    internal static Image Tile(string source, bool fromJar)
    {
        var image = new Image { Width = 36, Height = 36 };
        image.AttachedToVisualTree += async (_, _) =>
        {
            if (source.Length == 0) return;
            var key = fromJar ? source + File.GetLastWriteTimeUtc(source).Ticks : source;
            if (Cache.TryGetValue(key, out var old)) { image.Source = old; return; }
            await Readers.WaitAsync();
            try
            {
                if (Cache.TryGetValue(key, out old)) { image.Source = old; return; }
                var bitmap = fromJar ? await Task.Run(() => Jar(source)) : await Online(source);
                if (bitmap == null) return;
                if (Cache.Count >= 200) Cache.Remove(Cache.Keys.First());
                Cache[key] = bitmap; image.Source = bitmap;
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or JsonException or ArgumentException or InvalidOperationException) { }
            finally { Readers.Release(); }
        };
        return image;
    }
    private static Bitmap? Jar(string file)
    {
        using var jar = ZipFile.OpenRead(file);
        ZipArchiveEntry? icon = null;
        if (jar.GetEntry("fabric.mod.json") is { Length: < 1000000 } info)
        {
            using var input = info.Open(); using var metadata = JsonDocument.Parse(input);
            if (metadata.RootElement.TryGetProperty("icon", out var value))
            {
                var path = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ValueKind == JsonValueKind.Object ?
                    value.EnumerateObject().Where(v => v.Value.ValueKind == JsonValueKind.String).Select(v => v.Value.GetString()).FirstOrDefault() : null;
                if (path != null) icon = jar.GetEntry(path);
            }
        }
        icon ??= jar.Entries.FirstOrDefault(e => e.Name.Equals("logo.png", StringComparison.OrdinalIgnoreCase) || e.Name.Equals("icon.png", StringComparison.OrdinalIgnoreCase));
        if (icon == null || icon.Length > 2_000_000) return null;
        using var stream = icon.Open(); using var bytes = new MemoryStream();
        stream.CopyTo(bytes); bytes.Position = 0; return Bitmap.DecodeToWidth(bytes, 64);
    }
    private static async Task<Bitmap?> Online(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https") return null;
        using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 2_000_000) return null;
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var bytes = new MemoryStream(); var buffer = new byte[16384]; int n;
        while ((n = await stream.ReadAsync(buffer)) > 0) { if (bytes.Length + n > 2_000_000) return null; bytes.Write(buffer, 0, n); }
        bytes.Position = 0; return Bitmap.DecodeToWidth(bytes, 64);
    }
}
