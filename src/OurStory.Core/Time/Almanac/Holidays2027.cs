// Licensed under the MIT License.
namespace OurStory.Core.Time;

public static partial class ChineseAlmanac {
    private static HolidayPlan Plan2027() => new(2027, 1, "国办发明电〔2026〕10号",
        "https://www.forestry.gov.cn/lyj/1/szxx/20261105/695102.html", [
            new("元旦", new(2027, 1, 1), new(2027, 1, 3)),
            new("春节", new(2027, 2, 5), new(2027, 2, 13), new(2027, 1, 31), new(2027, 2, 14)),
            new("清明节", new(2027, 4, 3), new(2027, 4, 5)),
            new("劳动节", new(2027, 5, 1), new(2027, 5, 5), new DateOnly(2027, 5, 8)),
            new("端午节", new(2027, 6, 9), new(2027, 6, 9)),
            new("中秋节", new(2027, 9, 15), new(2027, 9, 15)),
            new("国庆节", new(2027, 10, 1), new(2027, 10, 7), new(2027, 9, 26), new(2027, 10, 9))
        ],
        // 每月两个节气的日号，按 https://www.hko.gov.hk/tc/gts/time/calendar/pdf/files/2027.pdf
        [5, 20, 4, 19, 6, 21, 5, 20, 6, 21, 6, 21, 7, 23, 8, 23, 8, 23, 8, 23, 7, 22, 7, 22]);
}
