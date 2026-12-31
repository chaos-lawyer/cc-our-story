// Licensed under the MIT License.
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Time;
using OurStory.Data;

namespace OurStory.Web.Infrastructure;

public sealed record DateCaption(string Text, string ShortText, bool Highlight, string Badge, string Details) {
    public string Accessible => Details.Length == 0 ? "" : "，" + Details.Replace(" · ", "，", StringComparison.Ordinal);
}

/// <summary>双人日历和日记共用个人显示偏好。只改变日期标注，不参与事件筛选和节日装扮。</summary>
public sealed record CalendarDisplay(bool Lunar = true, bool Festivals = true, bool Schedule = true) {
    private static string Key(int userId) => FormattableString.Invariant($"calendar.{userId}.display");

    public static async Task<CalendarDisplay> ReadAsync(OurStoryDbContext db, int userId, CancellationToken ct) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        var key = Key(userId);
        var saved = await db.Settings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).SingleOrDefaultAsync(ct);
        if (saved == null) return new();
        try {
            return JsonSerializer.Deserialize<CalendarDisplay>(saved, JsonSerializerOptions.Web) ?? new();
        } catch (JsonException) {
            return new();
        }
    }

    public async Task SaveAsync(OurStoryDbContext db, int userId, CancellationToken ct) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        var key = Key(userId);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var entry = await db.Settings.SingleOrDefaultAsync(s => s.Key == key, ct);
        if (entry == null) {
            entry = new() { Key = key };
            db.Settings.Add(entry);
        }
        entry.Value = JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
        entry.UpdatedAt = SiteClock.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public DateCaption Describe(DateOnly date) {
        var day = ChineseAlmanac.For(date);
        var details = new List<string>();
        var text = "";
        if (Lunar && day.Lunar is { } lunar) {
            text = lunar.Day == 1 ? ChineseLunarCalendar.MonthName(lunar.Month, lunar.IsLeapMonth)
                : ChineseLunarCalendar.DayName(lunar.Day);
            details.Add(lunar.DisplayText);
        }
        if (Festivals) {
            foreach (var id in day.FestivalIds) details.Add(ChineseAlmanac.FestivalNames[id]);
            // 清明作为节日显示一次。
            if (day.SolarTerm is { } term && term != "清明") details.Add(term);
            if (day.FestivalIds.Count > 0) text = ChineseAlmanac.FestivalNames[day.FestivalIds[0]];
            else if (day.SolarTerm != null) text = day.SolarTerm;
        }
        var badge = "";
        if (Schedule && day.Schedule is { } mark) {
            badge = mark.IsWorkday ? "班" : "休";
            details.Add(mark.Name + (mark.IsWorkday ? "调休补班" : "放假"));
        }
        var compact = text.Length == 3 && text.EndsWith('节') && text != "情人节" ? text[..2] : text;
        return new(text, compact, Festivals && day.FestivalIds.Count > 0, badge, string.Join(" · ", details));
    }
}
