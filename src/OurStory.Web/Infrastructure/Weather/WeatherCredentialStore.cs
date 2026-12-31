// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using OurStory.Core.Configuration;
using System.Security.Cryptography;

namespace OurStory.Web.Infrastructure;

/// <summary>凭证独立于普通设置、公开资源与备份清单，复用当前实例持久化的密钥环。</summary>
public sealed class WeatherCredentialStore(ConfigurationStore store, IDataProtectionProvider provider) {
    private readonly IDataProtector _protector = provider.CreateProtector("OurStory.Caiyun.Credentials.v1");
    private readonly string _path = Path.Combine(store.DataDirectory, "caiyun.credentials");

    internal CaiyunPair? Read() {
        try {
            var file = new FileInfo(_path);
            if (file.LinkTarget != null || file.Length is < 1 or > 8192) throw new InvalidDataException();
            var values = _protector.Unprotect(File.ReadAllText(_path)).Split('\n');
            if (values is [var key, var secret] && CaiyunPair.Parse(key,secret) is {} pair) return pair;
            throw new InvalidDataException();
        } catch (FileNotFoundException) { return null; }
    }

    internal void Write(CaiyunPair? pair) {
        if (pair == null) {
            File.Delete(_path);
            return;
        }
        var encrypted = _protector.Protect(pair.Key + "\n" + pair.Secret);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var output = new StreamWriter(temp, options)) output.Write(encrypted);
            File.Move(temp,_path,true);
        } finally {
            File.Delete(temp);
        }
    }

    internal static bool StorageError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException or FormatException;
}

// 不使用会把字段写入 ToString 的 record。
internal sealed class CaiyunPair {
    private CaiyunPair(string key, string secret) { Key = key; Secret = secret; }
    internal string Key { get; }
    internal string Secret { get; }
    internal static CaiyunPair? Parse(string? key, string? secret) {
        key = key?.Trim();
        secret = secret?.Trim();
        return key is { Length: > 0 and <= 256 } && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') &&
            secret is { Length: > 0 and <= 1024 } && !secret.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))
            ? new(key,secret) : null;
    }
}

public sealed record WeatherCredentialStatus(Guid Revision, string Source, bool HasDeployment) {
    public bool HasLocal => Source is "admin" or "unreadable";
    public bool Configured => Source is "admin" or "deployment";
}
