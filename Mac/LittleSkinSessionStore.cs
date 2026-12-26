using System.Text.Json;

namespace CIE;

internal sealed class LittleSkinSessionStore(string dataDirectory)
{
    private readonly string file = Path.Combine(dataDirectory, "auth", "littleskin.session");
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public LittleSkinLogin? Load()
    {
        if (!File.Exists(file)) return null;
        if (OperatingSystem.IsWindows() || new FileInfo(file).LinkTarget != null ||
            (File.GetUnixFileMode(file) & ~PrivateFile) != 0)
            throw new IOException("会话文件权限异常，请重新登录 LittleSkin。");
        var login = JsonSerializer.Deserialize<LittleSkinLogin>(File.ReadAllBytes(file));
        if (login?.SelectedProfile == null || string.IsNullOrWhiteSpace(login.AccessToken)
            || string.IsNullOrWhiteSpace(login.ClientToken) || !Guid.TryParseExact(login.SelectedProfile.Id, "N", out _)
            || string.IsNullOrWhiteSpace(login.SelectedProfile.Name))
            throw new InvalidDataException("保存的 LittleSkin 会话无效，请重新登录。");
        return login;
    }

    public void Save(LittleSkinLogin login)
    {
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var directory = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(directory, PrivateFile | UnixFileMode.UserExecute);
        var temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, new FileStreamOptions
            {
                Access = FileAccess.Write, Mode = FileMode.CreateNew, Share = FileShare.None,
                UnixCreateMode = PrivateFile
            }))
            {
                JsonSerializer.Serialize(stream, new { login.AccessToken, login.ClientToken, login.SelectedProfile });
            }
            if (File.GetUnixFileMode(temp) != PrivateFile)
                throw new IOException("存储位置不支持私有文件权限。");
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }

    public void Clear() => File.Delete(file);
}
