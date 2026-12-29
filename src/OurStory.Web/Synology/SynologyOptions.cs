// Licensed under the MIT License.
namespace OurStory.Web.Synology;

/// <summary>地址由部署者配置，站内用户无法指定接收凭据的服务器。</summary>
public sealed class SynologyOptions {
    public Uri? Server { get; }
    public bool Enabled => Server is not null;

    public SynologyOptions(string? url) {
        if (string.IsNullOrWhiteSpace(url)) {
            return;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && !(uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp))
            || uri.AbsolutePath != "/" || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0) {
            throw new InvalidOperationException("OURSTORY_SYNOLOGY_URL 需要填写 DSM 的 HTTPS 根地址，如 https://nas.example.com:5001。");
        }

        Server = uri;
    }
}
