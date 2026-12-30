// Licensed under the MIT License.
using System.Globalization;
using System.Text.RegularExpressions;

namespace OurStory.Core.Text;

/// <summary>日记表单与保存服务共用的天气选项和标签规则。</summary>
public static partial class MomentMetadata {
    public static IReadOnlyList<string> Weathers { get; } =
        ["晴", "多云", "阴", "小雨", "雨", "大雨", "雷雨", "雪", "大风", "雾"];

    [GeneratedRegex(@"[\s,，、#＃;；]+")]
    private static partial Regex Separators();

    private static IEnumerable<string> SplitTags(string? raw) =>
        Separators().Split(raw ?? "").Where(t => t.Length != 0).Distinct(StringComparer.OrdinalIgnoreCase);

    public static string? NormalizeTags(string? raw) {
        var tags = string.Join(',', SplitTags(raw));
        return tags.Length == 0 ? null : tags;
    }

    public static string? Validate(string? weather, string? tags) {
        if (!string.IsNullOrWhiteSpace(weather) && !Weathers.Contains(weather.Trim())) return "请从列表中选择天气。";
        if (tags?.Length > 256) return "标签输入最多 256 个字符。";
        var count = 0;
        foreach (var tag in SplitTags(tags)) {
            if (++count > 8) return "每篇日记最多添加 8 个标签。";
            if (tag.Any(char.IsControl)) return "标签中不能包含控制字符。";
            if (new StringInfo(tag).LengthInTextElements > 16) return "每个标签最多 16 个字符。";
        }
        return null;
    }
}
