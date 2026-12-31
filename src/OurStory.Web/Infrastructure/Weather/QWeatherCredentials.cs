// Licensed under the MIT License.
using Org.BouncyCastle.Asn1.EdEC;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OurStory.Web.Infrastructure;

// 不使用会把字段写入 ToString 的 record。私钥只在服务端用于签名和加密保存。
internal sealed class QWeatherCredentials {
    internal string Host { get; }
    private readonly string _developerId;
    private readonly string _projectId;
    private readonly string _keyId;
    private readonly Ed25519PrivateKeyParameters _key;

    private QWeatherCredentials(string host, string developerId, string projectId, string keyId, Ed25519PrivateKeyParameters key) {
        Host = host;
        _developerId = developerId;
        _projectId = projectId;
        _keyId = keyId;
        _key = key;
    }

    internal static QWeatherCredentials? FromDeployment(IConfiguration config, out string? error) {
        var supplied = false;
        string? Read(string field) {
            var name = "OURSTORY_QWEATHER_" + field;
            var path = config[name + "_FILE"];
            if (string.IsNullOrWhiteSpace(path)) {
                var value = config[name];
                supplied |= !string.IsNullOrWhiteSpace(value);
                return value;
            }
            supplied = true;
            try {
                if (!Path.IsPathFullyQualified(path) || new FileInfo(path).Length > 4096) return "";
                return File.ReadAllText(path).Trim();
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
                return "";
            }
        }
        var deployment = Parse(Read("API_HOST"), Read("DEVELOPER_ID"), Read("PROJECT_ID"), Read("KEY_ID"), Read("PRIVATE_KEY"), out error);
        if (!supplied) error = null;
        return deployment;
    }

    internal static QWeatherCredentials? Parse(string? host, string? developerId, string? projectId, string? keyId,
        string? privateKey, out string? error) {
        host = host?.Trim().ToLowerInvariant();
        developerId = developerId?.Trim();
        projectId = projectId?.Trim() ?? "";
        keyId = keyId?.Trim() ?? "";
        static bool ValidId(string id) => id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

        // 只允许和风分配的 DNS 主机名，避免将签名和位置发往自定义 URL。
        if (host is not { Length: > 0 and <= 253 } || !host.EndsWith(".qweatherapi.com", StringComparison.Ordinal)
            || host.Split('.').Any(label => label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-'
                || !label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))) {
            error = "请填写以 .qweatherapi.com 结尾的专属 API Host，不含协议、端口或路径。";
        } else if (developerId is not { Length: 10 } || developerId[0] != 'Q' || !developerId.All(char.IsAsciiLetterOrDigit)) {
            error = "开发者 ID 应为 Q 开头的 10 位字母或数字。";
        } else if (!ValidId(projectId) || !ValidId(keyId)) {
            error = "请核对项目 ID 和凭据 ID。";
        } else if (ReadKey(privateKey) is not { } key) {
            error = "请填写完整的 Ed25519 私钥（未加密的 PKCS#8 PEM，含首尾行）。";
        } else {
            error = null;
            return new(host, developerId, projectId, keyId, key);
        }
        return null;
    }

    private static Ed25519PrivateKeyParameters? ReadKey(string? input) {
        if (input is not { Length: > 0 and <= 4096 }) return null;
        var pem = input.Replace("\\r\\n", "\n").Replace("\\n", "\n").Trim();
        if (!PemEncoding.TryFind(pem, out var fields) || fields.Location.GetOffsetAndLength(pem.Length) != (0, pem.Length)
            || pem[fields.Label] != "PRIVATE KEY") return null;

        var der = Convert.FromBase64String(pem[fields.Base64Data]);
        try {
            // RFC 8410 的私钥可能附带公钥。只交给 Ed25519 实现解析，拒绝其他算法。
            var info = PrivateKeyInfo.GetInstance(der);
            if (!info.PrivateKeyAlgorithm.Algorithm.Equals(EdECObjectIdentifiers.id_Ed25519)
                || info.PrivateKeyAlgorithm.Parameters != null) return null;
            return PrivateKeyFactory.CreateKey(info) as Ed25519PrivateKeyParameters;
        } catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or ArithmeticException) {
            return null;
        } finally {
            CryptographicOperations.ZeroMemory(der);
        }
    }

    internal string EncodeForStorage() {
        var der = PrivateKeyInfoFactory.CreatePrivateKeyInfo(_key).GetEncoded();
        try {
            return string.Join('\n', Host, _developerId, _projectId, _keyId, PemEncoding.WriteString("PRIVATE KEY", der));
        } finally {
            CryptographicOperations.ZeroMemory(der);
        }
    }

    // https://dev.qweather.com/docs/configuration/authentication/
    internal string CreateToken(DateTimeOffset now) {
        var iat = now.ToUnixTimeSeconds() - 30;
        var header = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { alg = "EdDSA", kid = _keyId }));
        var payload = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { iss = _developerId, sub = _projectId, iat, exp = iat + 900 }));
        var input = header + "." + payload;
        var signer = new Ed25519Signer();
        signer.Init(true, _key);
        signer.BlockUpdate(Encoding.ASCII.GetBytes(input));
        return input + "." + Base64Url.EncodeToString(signer.GenerateSignature());
    }
}
