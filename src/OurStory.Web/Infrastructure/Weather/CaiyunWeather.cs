// Licensed under the MIT License.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OurStory.Web.Infrastructure;

public sealed record Sky(string Description, string? Label, string? Effect = null, int Strength = 0) {
    public static Sky From(string? skycon) => skycon switch {
        "CLEAR_DAY" or "CLEAR_NIGHT" => new("晴", "晴"),
        "PARTLY_CLOUDY_DAY" or "PARTLY_CLOUDY_NIGHT" => new("多云", "多云"),
        "CLOUDY" => new("阴", "阴"),
        "LIGHT_RAIN" => new("小雨", "小雨", "rain", 1),
        "MODERATE_RAIN" => new("中雨", "雨", "rain", 2),
        "HEAVY_RAIN" => new("大雨", "大雨", "rain", 3),
        "STORM_RAIN" => new("暴雨", "大雨", "rain", 3),
        "LIGHT_SNOW" => new("小雪", "雪", "snow", 1),
        "MODERATE_SNOW" => new("中雪", "雪", "snow", 2),
        "HEAVY_SNOW" => new("大雪", "雪", "snow", 3),
        "STORM_SNOW" => new("暴雪", "雪", "snow", 3),
        "FOG" => new("雾", "雾"),
        "WIND" => new("大风", "大风"),
        "DUST" => new("浮尘", null),
        "SAND" => new("沙尘", null),
        "LIGHT_HAZE" or "MODERATE_HAZE" or "HEAVY_HAZE" => new("霾", null),
        _ => new("暂无对应天气", null)
    };
}

public sealed record WeatherReading(Sky Sky, decimal? Celsius, DateTimeOffset Obtained);
public sealed record WeatherStatus(int Calls, int Successes, string Notice);

/// <summary>只有站内的主人可以取到所需的少数字段。原始响应、定位和密钥不写入日志或数据库。</summary>
public sealed class CaiyunWeather : IDisposable {
    private readonly WeatherCredentialStore? _store;
    private readonly CaiyunPair? _deployment;
    private CaiyunPair? _current;
    private WeatherCredentialStatus _credentials;
    private DateTimeOffset _nextTest;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly Lock _sync = new();
    private readonly Dictionary<(int User, WeatherPoint Place, DateOnly Day), Task<WeatherReading?>> _requests = [];
    private readonly Dictionary<int, Queue<DateTimeOffset>> _recent = [];
    private DateTimeOffset _cooldown;
    private WeatherStatus _status = new(0, 0, "尚未查询");
    public WeatherCredentialStatus Credentials { get { lock (_sync) return _credentials; } }
    public bool Configured => Credentials.Configured;
    public WeatherStatus Status { get { lock (_sync) return _status; } }
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    public CaiyunWeather(IConfiguration config, HttpMessageHandler handler, TimeProvider time, WeatherCredentialStore? store = null) {
        _store = store;
        _deployment = CaiyunPair.Parse(Secret(config, "OURSTORY_CAIYUN_APP_KEY"), Secret(config, "OURSTORY_CAIYUN_APP_SECRET"));
        try {
            var saved = store?.Read();
            _current = saved ?? _deployment;
            _credentials = Describe(saved);
        } catch (Exception ex) when (WeatherCredentialStore.StorageError(ex)) {
            // 已保存的凭证损坏时先暂停，避免静默使用另一账户的额度。
            _credentials = new(Guid.NewGuid(), "unreadable", _deployment != null);
            _status = new(0, 0, "无法读取后台凭证，请重新填写或清除。");
        }
        _time = time;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 96 * 1024 };
    }
    public void Dispose() => _http.Dispose();

    private static string Secret(IConfiguration config, string name) {
        var path = config[name + "_FILE"];
        if (string.IsNullOrWhiteSpace(path)) return config[name]?.Trim() ?? "";
        try {
            if (!Path.IsPathFullyQualified(path) || new FileInfo(path).Length > 4096) return "";
            return File.ReadAllText(path).Trim();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            return "";
        }
    }

    private WeatherCredentialStatus Describe(CaiyunPair? local) => new(Guid.NewGuid(),
        local != null ? "admin" : _deployment != null ? "deployment" : "none", _deployment != null);

    private const string Changed = "凭证已经变化，请核对后重试。";

    public string UpdateCredentials(Guid revision, string? key, string? secret, bool clear) {
        var pair = clear ? null : CaiyunPair.Parse(key, secret);
        if (!clear && pair == null) return "请填写格式正确的 App Key 和 App Secret，原配置未更改。";
        lock (_sync) {
            if (_credentials.Revision != revision || (clear && !_credentials.HasLocal)) return Changed;
            if (_store == null) return "凭证存储不可用。";
            try {
                _store.Write(pair);
            } catch (Exception ex) when (WeatherCredentialStore.StorageError(ex)) {
                return "无法保存凭证，请检查数据目录权限和站点密钥，原配置未更改。";
            }
            _current = pair ?? _deployment;
            _credentials = Describe(pair);
            _requests.Clear();
            _cooldown = default;
            _status = _status with { Notice = "当前凭证尚未查询。" };
            if (clear) return _deployment == null ? "已清除后台凭证，实况查询已暂停。" : "已清除后台凭证，恢复使用部署凭证。";
            return "后台凭证已保存，无需重启。请测试连接并确认天气开关。";
        }
    }

    // 手动测试使用固定城市，不读取个人偏好，也不复用缓存的天气。
    public async Task<string> TestAsync(Guid revision) {
        Task<WeatherReading?> probe;
        lock (_sync) {
            if (_credentials.Revision != revision) return Changed;
            if (_current == null) return "请先保存有效的彩云凭证。";
            var now = _time.GetUtcNow();
            if (now < _nextTest) return "测试过于频繁，请稍后重试。";
            if (_cooldown > now && _cooldown != DateTimeOffset.MaxValue) return _status.Notice;
            _nextTest = now.AddSeconds(15);
            _status = _status with { Calls = _status.Calls + 1 };
            probe = FetchAsync(WeatherPlaces.Cities["北京"], _current, revision);
        }
        var result = await probe;
        lock (_sync) {
            if (_credentials.Revision != revision) return Changed;
            if (result == null) return "连接测试失败。" + _status.Notice;
            if (_cooldown == DateTimeOffset.MaxValue) _cooldown = default;
            _status = _status with { Notice = "最近一次连接测试成功。" };
            return "连接成功，彩云实况接口可用。";
        }
    }

    public Task<WeatherReading?> LookupAsync(int user, WeatherPoint point, DateOnly day, bool oneTime = false) {
        lock (_sync) {
            var now = _time.GetUtcNow();
            if (_current == null || now < _cooldown) return Task.FromResult<WeatherReading?>(null);
            // 限额按账号独立计算，最多保留一个短时间窗口内的请求。
            foreach (var (place, job) in _requests.ToArray()) {
                if (job.IsCompleted && (!job.IsCompletedSuccessfully || job.Result == null ||
                        now - job.Result.Obtained >= Lifetime || place.Day != day)) _requests.Remove(place);
            }
            var key = (user, point, day);
            if (_requests.TryGetValue(key, out var pending)) return pending;
            if (!_recent.TryGetValue(user, out var times)) _recent[user] = times = new();
            while (times.TryPeek(out var stamp) && now - stamp >= Lifetime) times.Dequeue();
            if (times.Count >= 8) return Task.FromResult<WeatherReading?>(null);
            times.Enqueue(now);
            _status = _status with { Calls = _status.Calls + 1 };
            var task = _requests[key] = FetchAsync(point, _current, _credentials.Revision);
            // 一次定位的坐标只用于合并进行中的同点请求，返回后立即丢弃。
            if (oneTime) _ = ForgetLocationAsync(key, task);
            return task;
        }
    }

    private async Task ForgetLocationAsync((int User, WeatherPoint Place, DateOnly Day) key, Task<WeatherReading?> job) {
        await ((Task)job).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lock (_sync) {
            if (_requests.TryGetValue(key, out var current) && ReferenceEquals(current, job)) _requests.Remove(key);
        }
    }

    private WeatherReading? Failure(Guid revision, string notice, TimeSpan? pause = null) {
        lock (_sync) {
            if (_credentials.Revision == revision && _cooldown != DateTimeOffset.MaxValue) {
                _status = _status with { Notice = notice };
                var waitUntil = pause.HasValue ? _time.GetUtcNow() + pause.Value : DateTimeOffset.MaxValue;
                if (waitUntil > _cooldown) _cooldown = waitUntil;
            }
        }
        return null;
    }

    // https://docs.caiyunapp.com/weather-api/v2/v2.6/auth.html
    // v2.6 的 URL Safe Base64 保留末尾等号。查询串为空时仍保留分隔符。
    private async Task<WeatherReading?> FetchAsync(WeatherPoint point, CaiyunPair credentials, Guid revision) {
        var path = FormattableString.Invariant($"/v2.6/{credentials.Key}/{point.Longitude:F2},{point.Latitude:F2}/realtime");
        var nonce = Guid.NewGuid().ToString("D");
        var timestamp = _time.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var payload = $"GET:{path}::{credentials.Key}:{nonce}:{timestamp}";
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(credentials.Secret), Encoding.UTF8.GetBytes(payload));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.caiyunapp.com" + path);
        request.Headers.Add("x-cy-nonce", nonce);
        request.Headers.Add("x-cy-timestamp", timestamp);
        request.Headers.Add("x-cy-signature", Convert.ToBase64String(signature).Replace('+', '-').Replace('/', '_'));
        try {
            using var response = await _http.SendAsync(request);
            switch ((int)response.StatusCode) {
                case 400 or 401 or 403:
                    return Failure(revision, "鉴权未通过，已暂停。请核对凭证、权限和系统时间后重新测试。");
                case 429:
                    var retry = response.Headers.RetryAfter;
                    var delay = retry?.Delta ?? retry?.Date - _time.GetUtcNow() ?? Lifetime;
                    return Failure(revision, "调用受限，已暂停。请检查彩云用量。", TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 60, 86400)));
                case 200: break;
                default: return Failure(revision, "彩云服务暂时不可用。", TimeSpan.FromMinutes(1));
            }
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            var root = doc.RootElement;
            if (root.GetProperty("status").GetString() != "ok") return Failure(revision, "实况查询未成功。", Lifetime);
            var live = root.GetProperty("result").GetProperty("realtime");
            if (live.GetProperty("status").GetString() != "ok") return Failure(revision, "暂时没有实况。", Lifetime);
            var obtained = _time.GetUtcNow();
            if (root.TryGetProperty("server_time", out var stamp) &&
                (!stamp.TryGetInt64(out var seconds) || seconds < obtained.ToUnixTimeSeconds() - Lifetime.TotalSeconds ||
                 seconds > obtained.ToUnixTimeSeconds() + 300))
                return Failure(revision, "实况已过期，请检查系统时间。", TimeSpan.FromMinutes(1));
            var sky = Sky.From(live.TryGetProperty("skycon", out var code) ? code.GetString() : null);
            decimal? temp = live.TryGetProperty("temperature", out var t) && t.ValueKind == JsonValueKind.Number &&
                t.TryGetDecimal(out var value) && value is >= -100 and <= 100 ? Math.Round(value, 1) : null;
            lock (_sync) {
                if (_credentials.Revision != revision) return null;
                _status = new(_status.Calls, _status.Successes + 1, _cooldown > obtained ? _status.Notice : "最近一次查询成功");
            }
            return new(sky, temp, obtained);
        } catch (OperationCanceledException) {
            return Failure(revision, "查询超时。", TimeSpan.FromMinutes(1));
        } catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or
            JsonException or KeyNotFoundException or FormatException) {
            return Failure(revision, "无法取得实况，请稍后再试。", TimeSpan.FromMinutes(1));
        }
    }
}
