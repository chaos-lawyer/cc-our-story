// Licensed under the MIT License.
namespace OurStory.Web.Infrastructure;

/// <summary>只保留约一公里精度的查询点。大陆使用 GCJ-02，其余使用 WGS84。</summary>
public readonly record struct WeatherPoint(decimal Longitude, decimal Latitude) {
    // 区域由用户显式选择，不用包围框猜测港澳台和边境。范围只作明显错误检查。
    public static WeatherPoint? From(decimal? longitude, decimal? latitude, string? region) {
        if (longitude is not (>= -180 and <= 180) || latitude is not (>= -90 and <= 90)) return null;
        var lon = longitude.Value;
        var lat = latitude.Value;
        if (region == "world") return Coarse(lon, lat);
        if (region is not ("mainland" or "gcj02") || lon is < 73 or > 136 || lat is < 3 or > 54) return null;
        if (region == "gcj02") return Coarse(lon, lat);
        return Mainland((double)lon, (double)lat);
    }

    private static WeatherPoint Coarse(decimal lon, decimal lat) => new(
        Math.Round(lon, 2, MidpointRounding.AwayFromZero), Math.Round(lat, 2, MidpointRounding.AwayFromZero));

    // WGS84 -> GCJ-02. Adapted from coordtransform 2.1.2, © 2015 记忆的残骸, MIT (see below).
    private static WeatherPoint Mainland(double lon, double lat) {
        const double a = 6378245, e2 = 0.00669342162296594323;
        var x = lon - 105;
        var y = lat - 35;
        var root = Math.Sqrt(Math.Abs(x));
        static double Wave(double t, int low, int high) => (low * Math.Sin(Math.PI * t) +
            high * Math.Sin(Math.PI * t / 3)) * (2d / 3);
        var common = Wave(6 * x, 20, 20);
        var north = -100 + 2 * x + 3 * y + .2 * y * y + .1 * x * y + .2 * root + common +
            Wave(y, 20, 40) + (160 * Math.Sin(y * Math.PI / 12) + 320 * Math.Sin(y * Math.PI / 30)) * (2d / 3);
        var east = 300 + x + 2 * y + .1 * x * x + .1 * x * y + .1 * root + common +
            Wave(x, 20, 40) + (150 * Math.Sin(x * Math.PI / 12) + 300 * Math.Sin(x * Math.PI / 30)) * (2d / 3);
        var phi = lat * Math.PI / 180;
        var scale = 1 - e2 * Math.Pow(Math.Sin(phi), 2);
        var degrees = 180 * Math.Sqrt(scale) / (a * Math.PI);
        return Coarse((decimal)(lon + east * degrees / Math.Cos(phi)), (decimal)(lat + north * degrees * scale / (1 - e2)));
    }
}

public static class WeatherPlaces {
    // Selected WGS84 city centres from GeoNames cities15000, 2026-12-30, CC BY 4.0.
    // https://www.geonames.org/export/ — translated and rounded for weather suggestions.
    public static IReadOnlyDictionary<string, WeatherPoint> Cities { get; } = new Dictionary<string, WeatherPoint> {
        ["澳门"] = WeatherPoint.From(113.54611m, 22.20056m, "world")!.Value,
        ["保定"] = WeatherPoint.From(115.46246m, 38.87288m, "mainland")!.Value,
        ["北京"] = WeatherPoint.From(116.39723m, 39.9075m, "mainland")!.Value,
        ["常州"] = WeatherPoint.From(119.95401m, 31.77359m, "mainland")!.Value,
        ["长春"] = WeatherPoint.From(125.32278m, 43.88m, "mainland")!.Value,
        ["长沙"] = WeatherPoint.From(112.97087m, 28.19874m, "mainland")!.Value,
        ["长治"] = WeatherPoint.From(113.10528m, 36.18389m, "mainland")!.Value,
        ["成都"] = WeatherPoint.From(104.06667m, 30.66667m, "mainland")!.Value,
        ["大理"] = WeatherPoint.From(100.21229m, 25.58474m, "mainland")!.Value,
        ["大连"] = WeatherPoint.From(121.60222m, 38.91222m, "mainland")!.Value,
        ["大同"] = WeatherPoint.From(113.29139m, 40.09361m, "mainland")!.Value,
        ["东莞"] = WeatherPoint.From(113.74866m, 23.01797m, "mainland")!.Value,
        ["鄂尔多斯"] = WeatherPoint.From(109.78157m, 39.6086m, "mainland")!.Value,
        ["佛山"] = WeatherPoint.From(113.13148m, 23.02677m, "mainland")!.Value,
        ["福州"] = WeatherPoint.From(119.30611m, 26.06139m, "mainland")!.Value,
        ["广州"] = WeatherPoint.From(113.25m, 23.11667m, "mainland")!.Value,
        ["桂林"] = WeatherPoint.From(110.29639m, 25.28022m, "mainland")!.Value,
        ["贵阳"] = WeatherPoint.From(106.71667m, 26.58333m, "mainland")!.Value,
        ["哈尔滨"] = WeatherPoint.From(126.65m, 45.75m, "mainland")!.Value,
        ["海口"] = WeatherPoint.From(110.34651m, 20.03421m, "mainland")!.Value,
        ["杭州"] = WeatherPoint.From(120.16142m, 30.29365m, "mainland")!.Value,
        ["合肥"] = WeatherPoint.From(117.28083m, 31.86389m, "mainland")!.Value,
        ["呼和浩特"] = WeatherPoint.From(111.65222m, 40.81056m, "mainland")!.Value,
        ["济南"] = WeatherPoint.From(116.99722m, 36.66833m, "mainland")!.Value,
        ["嘉兴"] = WeatherPoint.From(120.75m, 30.7522m, "mainland")!.Value,
        ["晋城"] = WeatherPoint.From(112.83278m, 35.50222m, "mainland")!.Value,
        ["晋中"] = WeatherPoint.From(112.75471m, 37.68403m, "mainland")!.Value,
        ["开封"] = WeatherPoint.From(114.30742m, 34.7986m, "mainland")!.Value,
        ["昆明"] = WeatherPoint.From(102.71833m, 25.03889m, "mainland")!.Value,
        ["拉萨"] = WeatherPoint.From(91.1m, 29.65m, "mainland")!.Value,
        ["兰州"] = WeatherPoint.From(103.83987m, 36.05701m, "mainland")!.Value,
        ["丽江"] = WeatherPoint.From(100.22072m, 26.86879m, "mainland")!.Value,
        ["临汾"] = WeatherPoint.From(111.51889m, 36.08889m, "mainland")!.Value,
        ["吕梁"] = WeatherPoint.From(111.14436m, 37.5192m, "mainland")!.Value,
        ["洛阳"] = WeatherPoint.From(112.43684m, 34.67345m, "mainland")!.Value,
        ["绵阳"] = WeatherPoint.From(104.68168m, 31.46784m, "mainland")!.Value,
        ["南昌"] = WeatherPoint.From(115.85306m, 28.68396m, "mainland")!.Value,
        ["南京"] = WeatherPoint.From(118.77778m, 32.06167m, "mainland")!.Value,
        ["南宁"] = WeatherPoint.From(108.31667m, 22.81667m, "mainland")!.Value,
        ["南通"] = WeatherPoint.From(120.87472m, 32.03028m, "mainland")!.Value,
        ["宁波"] = WeatherPoint.From(121.54945m, 29.87819m, "mainland")!.Value,
        ["秦皇岛"] = WeatherPoint.From(119.58936m, 39.94104m, "mainland")!.Value,
        ["青岛"] = WeatherPoint.From(120.38042m, 36.06488m, "mainland")!.Value,
        ["泉州"] = WeatherPoint.From(118.58583m, 24.91389m, "mainland")!.Value,
        ["三亚"] = WeatherPoint.From(109.50947m, 18.25435m, "mainland")!.Value,
        ["汕头"] = WeatherPoint.From(116.67876m, 23.35489m, "mainland")!.Value,
        ["上海"] = WeatherPoint.From(121.45806m, 31.22222m, "mainland")!.Value,
        ["绍兴"] = WeatherPoint.From(120.57864m, 30.00237m, "mainland")!.Value,
        ["深圳"] = WeatherPoint.From(114.0683m, 22.54554m, "mainland")!.Value,
        ["沈阳"] = WeatherPoint.From(123.43278m, 41.79222m, "mainland")!.Value,
        ["石家庄"] = WeatherPoint.From(114.47861m, 38.04139m, "mainland")!.Value,
        ["朔州"] = WeatherPoint.From(112.4225m, 39.31583m, "mainland")!.Value,
        ["苏州"] = WeatherPoint.From(120.59538m, 31.30408m, "mainland")!.Value,
        ["台北"] = WeatherPoint.From(121.52639m, 25.05306m, "world")!.Value,
        ["太原"] = WeatherPoint.From(112.56028m, 37.86944m, "mainland")!.Value,
        ["唐山"] = WeatherPoint.From(118.18319m, 39.64381m, "mainland")!.Value,
        ["天津"] = WeatherPoint.From(117.17667m, 39.14222m, "mainland")!.Value,
        ["威海"] = WeatherPoint.From(122.11356m, 37.50914m, "mainland")!.Value,
        ["温州"] = WeatherPoint.From(120.66682m, 27.99942m, "mainland")!.Value,
        ["乌鲁木齐"] = WeatherPoint.From(87.60046m, 43.80096m, "mainland")!.Value,
        ["无锡"] = WeatherPoint.From(120.28857m, 31.56887m, "mainland")!.Value,
        ["武汉"] = WeatherPoint.From(114.26667m, 30.58333m, "mainland")!.Value,
        ["西安"] = WeatherPoint.From(108.92861m, 34.25833m, "mainland")!.Value,
        ["西宁"] = WeatherPoint.From(101.75739m, 36.62554m, "mainland")!.Value,
        ["厦门"] = WeatherPoint.From(118.08187m, 24.47979m, "mainland")!.Value,
        ["咸阳"] = WeatherPoint.From(108.70261m, 34.33778m, "mainland")!.Value,
        ["香港"] = WeatherPoint.From(114.17469m, 22.27832m, "world")!.Value,
        ["忻州"] = WeatherPoint.From(112.73333m, 38.40917m, "mainland")!.Value,
        ["徐州"] = WeatherPoint.From(117.28386m, 34.20442m, "mainland")!.Value,
        ["烟台"] = WeatherPoint.From(121.44081m, 37.47649m, "mainland")!.Value,
        ["扬州"] = WeatherPoint.From(119.43583m, 32.39722m, "mainland")!.Value,
        ["阳泉"] = WeatherPoint.From(113.56333m, 37.8575m, "mainland")!.Value,
        ["宜昌"] = WeatherPoint.From(111.28472m, 30.71444m, "mainland")!.Value,
        ["义乌"] = WeatherPoint.From(120.07676m, 29.31506m, "mainland")!.Value,
        ["银川"] = WeatherPoint.From(106.27306m, 38.46806m, "mainland")!.Value,
        ["运城"] = WeatherPoint.From(110.99278m, 35.02306m, "mainland")!.Value,
        ["张家口"] = WeatherPoint.From(114.87139m, 40.78341m, "mainland")!.Value,
        ["郑州"] = WeatherPoint.From(113.64861m, 34.75778m, "mainland")!.Value,
        ["重庆"] = WeatherPoint.From(106.55771m, 29.56026m, "mainland")!.Value,
        ["珠海"] = WeatherPoint.From(113.56778m, 22.27694m, "mainland")!.Value,
        ["淄博"] = WeatherPoint.From(118.06333m, 36.79056m, "mainland")!.Value,
    };
}

/*
The MIT License (MIT)

Copyright (c) 2015 记忆的残骸

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

*/
