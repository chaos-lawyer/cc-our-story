// Licensed under the MIT License.
using System.Net;
using System.Text.Json;

namespace OurStory.Web.Infrastructure;

public sealed record Sky(string Description, string? Label, string? Effect = null, int Strength = 0) {
    // https://dev.qweather.com/docs/api/weather/weather-conditions/
    // 原样显示本地化描述，建议只用日记已有标签。混合降水、霾等留给用户手选。
    public static Sky From(string code, string description) => code switch {
        "100" => new(description, "晴"),
        "101" or "102" or "103" => new(description, "多云"),
        "104" => new(description, "阴"),
        "300" or "306" or "313" or "314" or "315" or "399" => new(description, "雨", "rain", 2),
        "302" => new(description, "雷雨", "rain", 2),
        "303" or "304" => new(description, "雷雨", "rain", 3),
        "305" or "309" => new(description, "小雨", "rain", 1),
        "301" or "307" or "308" or "310" or "311" or "312" or "316" or "317" or "318" => new(description, "大雨", "rain", 3),
        "400" or "407" => new(description, "雪", "snow", 1),
        "401" or "408" or "409" or "499" => new(description, "雪", "snow", 2),
        "402" or "403" or "410" => new(description, "雪", "snow", 3),
        "500" or "501" or "509" or "510" or "514" or "515" => new(description, "雾"),
        _ => new(description, null)
    };
}

public sealed record WeatherReading(Sky Sky, decimal? Celsius, DateTimeOffset Obtained, string[] Attributions);
public sealed record WeatherStatus(int Calls, int Successes, string Notice);

/// <summary>只有站内的主人可以取到所需的少数字段。原始响应、定位和密钥不写入日志或数据库。</summary>
public sealed class QWeatherService : IDisposable {
    private readonly WeatherCredentialStore? _store;
    private readonly QWeatherCredentials? _deployment;
    private QWeatherCredentials? _current;
    private WeatherCredentialStatus _credentials;
    private DateTimeOffset _nextTest;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly Lock _sync = new();
    private readonly Dictionary<(int User, WeatherPoint Place, DateOnly Day), Task<WeatherReading?>> _requests = [];
    private readonly Dictionary<int, Queue<DateTimeOffset>> _recent = [];
    private DateTimeOffset _cooldown;
    private bool _authPaused;
    private WeatherStatus _status = new(0, 0, "尚未查询");
    public WeatherCredentialStatus Credentials { get { lock (_sync) return _credentials; } }
    public bool Configured => Credentials.Configured;
    public WeatherStatus Status { get { lock (_sync) return _status; } }
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    public QWeatherService(IConfiguration config, HttpMessageHandler handler, TimeProvider time, WeatherCredentialStore? store = null) {
        _store = store;
        _deployment = QWeatherCredentials.FromDeployment(config, out var deploymentError);
        try {
            var saved = store?.Read();
            _current = saved ?? _deployment;
            _credentials = Describe(saved);
            if (saved == null && deploymentError != null) _status = new(0, 0, "部署配置无效。" + deploymentError);
        } catch (Exception ex) when (WeatherCredentialStore.StorageError(ex)) {
            // 已保存的凭证损坏时先暂停，避免静默使用另一账户的额度。
            _credentials = new(Guid.NewGuid(), "unreadable", _deployment != null);
            _status = new(0, 0, "无法读取后台凭证，请重新填写或清除。");
        }
        _time = time;
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 96 * 1024 };
    }
    public void Dispose() => _http.Dispose();

    private WeatherCredentialStatus Describe(QWeatherCredentials? local) => new(Guid.NewGuid(),
        local != null ? "admin" : _deployment != null ? "deployment" : "none", _deployment != null);

    private const string Changed = "凭证已经变化，请核对后重试。";

    public string UpdateCredentials(Guid revision, string? host, string? developerId, string? projectId, string? keyId,
        string? privateKey, bool clear) {
        QWeatherCredentials? saved = null;
        if (!clear) {
            saved = QWeatherCredentials.Parse(host, developerId, projectId, keyId, privateKey, out var error);
            if (saved == null) return error + "原配置未更改。";
        }
        lock (_sync) {
            if (_credentials.Revision != revision || (clear && !_credentials.HasLocal)) return Changed;
            if (_store == null) return "凭证存储不可用。";
            try {
                _store.Write(saved);
            } catch (Exception ex) when (WeatherCredentialStore.StorageError(ex)) {
                return "无法保存凭证，请检查数据目录权限和站点密钥，原配置未更改。";
            }
            _current = saved ?? _deployment;
            _credentials = Describe(saved);
            _requests.Clear();
            _cooldown = default;
            _authPaused = false;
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
            if (_current == null) return "请先保存有效的和风天气凭证。";
            var now = _time.GetUtcNow();
            if (now < _nextTest) return "测试过于频繁，请稍后重试。";
            if (_cooldown > now) return _status.Notice;
            _nextTest = now.AddSeconds(15);
            _status = _status with { Calls = _status.Calls + 1 };
            probe = FetchAsync(WeatherPlaces.Cities["北京"], _current, revision);
        }
        var result = await probe;
        lock (_sync) {
            if (_credentials.Revision != revision) return Changed;
            if (result == null) return "连接测试失败。" + _status.Notice;
            _authPaused = false;
            _status = _status with { Notice = "最近一次连接测试成功。" };
            return "连接成功，和风天气实况接口可用。";
        }
    }

    public Task<WeatherReading?> LookupAsync(int user, WeatherPoint point, DateOnly day, bool oneTime = false) {
        lock (_sync) {
            var now = _time.GetUtcNow();
            if (_current == null || _authPaused || now < _cooldown) return Task.FromResult<WeatherReading?>(null);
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
            if (_credentials.Revision == revision) {
                _status = _status with { Notice = notice };
                // 鉴权失败后只允许手动测试。即便测试也必须遵守服务商的限流时间。
                if (pause is { } delay) {
                    var until = _time.GetUtcNow() + delay;
                    if (until > _cooldown) _cooldown = until;
                } else _authPaused = true;
            }
        }
        return null;
    }

    private sealed record CurrentWeather(Metadata? Metadata, DateTimeOffset? ValidTime, Condition? Condition, Temperature? Temperature);
    private sealed record Metadata(bool? ZeroResult, string[]? Attributions);
    private sealed record Condition(string? Code, string? Text);
    private sealed record Temperature(decimal? Value, string? Unit);

    // https://dev.qweather.com/docs/api/weather/weather-current/ — v1 路径先纬度后经度。
    private async Task<WeatherReading?> FetchAsync(WeatherPoint point, QWeatherCredentials credentials, Guid revision) {
        var url = FormattableString.Invariant($"https://{credentials.Host}/weather/v1/current/{point.Latitude:F2}/{point.Longitude:F2}?lang=zh-hans");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new("Bearer", credentials.CreateToken(_time.GetUtcNow()));
        try {
            using var response = await _http.SendAsync(request);
            switch (response.StatusCode) {
                case HttpStatusCode.BadRequest:
                    return Failure(revision, "无法查询这个位置，请尝试其他城市。", TimeSpan.Zero);
                case HttpStatusCode.Unauthorized:
                    return Failure(revision, "JWT 鉴权未通过，已暂停。请核对三个 ID、密钥配对和系统时间后重新测试。");
                case HttpStatusCode.Forbidden:
                    return Failure(revision, "和风天气拒绝访问，已暂停。请核对 API Host、权限和额度后重新测试。");
                case HttpStatusCode.TooManyRequests:
                    var retry = response.Headers.RetryAfter;
                    var delay = retry?.Delta ?? retry?.Date - _time.GetUtcNow() ?? Lifetime;
                    return Failure(revision, "调用受限，已暂停。请检查和风天气用量。", TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 60, 86400)));
                case HttpStatusCode.OK: break;
                default: return Failure(revision, "和风天气服务暂时不可用。", TimeSpan.FromMinutes(1));
            }
            var live = JsonSerializer.Deserialize<CurrentWeather>(await response.Content.ReadAsByteArrayAsync(), JsonSerializerOptions.Web);
            if (live?.Metadata?.ZeroResult == true) return Failure(revision, "该位置暂无实况。", TimeSpan.Zero);
            if (live?.Condition is not { Code: { Length: > 0 } code, Text: { Length: > 0 and <= 64 } text }
                || string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl) || live.ValidTime is not { } validTime)
                return Failure(revision, "实况数据不完整。", TimeSpan.FromMinutes(1));
            var obtained = _time.GetUtcNow();
            if (obtained - validTime > Lifetime || validTime - obtained > TimeSpan.FromMinutes(5))
                return Failure(revision, "实况已过期，请检查系统时间。", TimeSpan.FromMinutes(1));
            decimal? temp = live.Temperature is { Unit: "°C", Value: decimal value } && value is >= -100 and <= 100
                ? Math.Round(value, 1) : null;
            lock (_sync) {
                if (_credentials.Revision != revision) return null;
                _status = new(_status.Calls, _status.Successes + 1, _authPaused || _cooldown > obtained ? _status.Notice : "最近一次查询成功");
            }
            return new(Sky.From(code, text), temp, obtained, live.Metadata?.Attributions ?? []);
        } catch (OperationCanceledException) {
            return Failure(revision, "查询超时。", TimeSpan.FromMinutes(1));
        } catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException) {
            return Failure(revision, "无法取得实况，请稍后再试。", TimeSpan.FromMinutes(1));
        }
    }
}
