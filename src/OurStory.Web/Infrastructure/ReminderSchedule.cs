// Licensed under the MIT License.
namespace OurStory.Web.Infrastructure;

/// <summary>平时每五分钟查一次，在跨日前额外检查一次，避免错过深夜的提醒。</summary>
internal static class ReminderSchedule {
    internal static TimeSpan NextDelay(DateTime localNow) {
        var normal = TimeSpan.FromMinutes(5);
        var lastCheck = localNow.Date.AddDays(1).AddMinutes(-1) - localNow;
        return lastCheck > TimeSpan.Zero && lastCheck < normal ? lastCheck : normal;
    }
}
