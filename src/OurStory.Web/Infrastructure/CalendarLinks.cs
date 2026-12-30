// Licensed under the MIT License.
using System.Globalization;

namespace OurStory.Web.Infrastructure;

public static class CalendarLinks {
    public static string Month(DateOnly date) => $"/calendar?year={date.Year}&month={date.Month}";
    public static string Day(DateOnly date) => $"{Month(date)}#day-{date.Day}";
    public static string Write(DateOnly date) => $"/admin/moments/edit?date={date:yyyy-MM-dd}&from=calendar";

    // 只传日期，提交后使用站内固定路由，不接受任意返回地址。
    public static DateOnly? FromQuery(HttpRequest request) =>
        request.Query["from"] == "calendar" && DateOnly.TryParseExact(request.Query["date"], "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year is >= 1902 and <= 2099 ? date : null;
}
