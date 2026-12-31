// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using OurStory.Core.Configuration;
using System.Security.Cryptography;

namespace OurStory.Web.Infrastructure;

/// <summary>凭证独立于普通设置、公开资源与备份清单，复用当前实例持久化的密钥环。</summary>
public sealed class WeatherCredentialStore(ConfigurationStore store, IDataProtectionProvider provider) {
    private readonly IDataProtector _protector = provider.CreateProtector("OurStory.QWeather.Credentials.v1");
    private readonly string _path = Path.Combine(store.DataDirectory, "qweather.credentials");

    internal QWeatherCredentials? Read() {
        try {
            var file = new FileInfo(_path);
            if (file.LinkTarget != null || file.Length is < 1 or > 8192) throw new InvalidDataException();
            var values = _protector.Unprotect(File.ReadAllText(_path)).Split('\n', 5);
            if (values is [var host, var developerId, var projectId, var keyId, var pem] &&
                QWeatherCredentials.Parse(host, developerId, projectId, keyId, pem, out _) is { } credentials) return credentials;
            throw new InvalidDataException();
        } catch (FileNotFoundException) { return null; }
    }

    internal void Write(QWeatherCredentials? credentials) {
        if (credentials == null) {
            File.Delete(_path);
            return;
        }
        var encrypted = _protector.Protect(credentials.EncodeForStorage());
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var output = new StreamWriter(temp, options)) output.Write(encrypted);
            File.Move(temp, _path, true);
        } finally {
            File.Delete(temp);
        }
    }

    internal static bool StorageError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException or FormatException;
}

public sealed record WeatherCredentialStatus(Guid Revision, string Source, bool HasDeployment) {
    public bool HasLocal => Source is "admin" or "unreadable";
    public bool Configured => Source is "admin" or "deployment";
}
