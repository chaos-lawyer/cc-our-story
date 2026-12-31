// Licensed under the MIT License.
namespace OurStory.Core.Time;

public static partial class ChineseAlmanac {
    private static HolidayPlan Plan2026() => new(2026, 1, "国办发明电〔2025〕7号",
        "https://www.beijing.gov.cn/zhengce/zhengcefagui/202511/t20251104_4258873.html", [
            new("元旦", new(2026, 1, 1), new(2026, 1, 3), new DateOnly(2026, 1, 4)),
            new("春节", new(2026, 2, 15), new(2026, 2, 23), new(2026, 2, 14), new(2026, 2, 28)),
            new("清明节", new(2026, 4, 4), new(2026, 4, 6)),
            new("劳动节", new(2026, 5, 1), new(2026, 5, 5), new DateOnly(2026, 5, 9)),
            new("端午节", new(2026, 6, 19), new(2026, 6, 21)),
            new("中秋节", new(2026, 9, 25), new(2026, 9, 27)),
            new("国庆节", new(2026, 10, 1), new(2026, 10, 7), new(2026, 9, 20), new(2026, 10, 10))
        ],
        // 每月两个节气的日号，按 https://www.hko.gov.hk/tc/gts/time/calendar/pdf/files/2026.pdf
        [5, 20, 4, 18, 5, 20, 5, 20, 5, 21, 5, 21, 7, 23, 7, 23, 7, 23, 8, 23, 7, 22, 7, 22]);
}
