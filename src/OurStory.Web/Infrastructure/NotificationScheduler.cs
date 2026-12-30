// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Anniversaries;
using OurStory.Services.Notifications;

namespace OurStory.Web.Infrastructure;

/// <summary>
/// 到点提醒：今天或者明天有要过的日子
/// </summary>
internal sealed class NotificationScheduler(
    IServiceScopeFactory scopes,
    SiteClock clock,
    ILogger<NotificationScheduler> logger) : BackgroundService {
    /// <summary>
    /// 迟到多久就不再补发。站点停了一整天再开机，昨晚那条提醒已经没意义了
    /// </summary>
    private const int GraceMinutes = 30;

    /// <summary>
    /// 执行后台循环
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        while (!stoppingToken.IsCancellationRequested) {
            try {
                await TickAsync(stoppingToken);
            } catch (Exception exception) when (exception is not OperationCanceledException) {
                logger.LogError(exception, "检查纪念日提醒时出错");
            }
            await Task.Delay(ReminderSchedule.NextDelay(clock.LocalNow), stoppingToken);
        }
    }

    #region 私有方法

    private async Task TickAsync(CancellationToken cancellationToken) {
        await using var scope = scopes.CreateAsyncScope();
        var provider = scope.ServiceProvider;

        var notifications = provider.GetRequiredService<INotificationService>();
        if (!notifications.HasConfiguredChannel) {
            return;
        }

        var db = provider.GetRequiredService<OurStoryDbContext>();

        var today = clock.TodayKey;
        var minutes = (clock.LocalNow.Hour * 60) + clock.LocalNow.Minute;

        var due = await db.NotificationSettings
            .Where(setting => setting.Enabled
                && setting.Anniversaries
                && setting.LastAnniversaryOn != today
                && setting.RemindMinutes <= minutes
                && setting.RemindMinutes >= minutes - GraceMinutes)
            .ToListAsync(cancellationToken);

        if (due.Count == 0) {
            return;
        }

        var anniversaries = await provider.GetRequiredService<IAnniversaryService>().GetAllAsync(cancellationToken);
        var message = Upcoming(anniversaries);
        var nextWeek = clock.Today.AddDays(7);
        var together = provider.GetRequiredService<TogetherService>();
        var queue = provider.GetRequiredService<INotificationQueue>();
        var reviews = provider.GetRequiredService<PactReviews>();
        var notices = provider.GetRequiredService<PactNotices>();

        foreach (var setting in due) {
            setting.LastAnniversaryOn = today;
            if ((await reviews.NextAsync(setting.UserId, cancellationToken))?.Date == clock.Today)
                notices.Review(setting.UserId, true);

            var reminder = message;
            if (await together.PairAsync(setting.UserId, cancellationToken) is { } pair) {
                var next = await PlanBook.ActiveItems(db, pair)
                    .Where(p => p.Due == nextWeek && p.RemindWeek && !p.Done)
                    .OrderBy(p => p.Id).Select(p => new { p.SharedPlanId, p.Id }).Take(2).ToListAsync(cancellationToken);
                if (next.Count > 0) {
                    var url = next.Count == 1 ? PlanBook.Link(next[0].SharedPlanId, next[0].Id) : "/plans";
                    reminder = message is null
                        ? new PushMessage("还有一周", "计划里有事等我们一起准备。", url, "plan-week")
                        : new PushMessage(message.Title, message.Body + "。还有一周的计划也等你来看看。", url, message.Tag);
                }
            }
            if (reminder is not null) {
                _ = queue.Enqueue(NotificationRequest.ToUser(NotificationTopic.Anniversary, setting.UserId, reminder));
            }
        }

        _ = await db.SaveChangesAsync(cancellationToken);
    }

    private static PushMessage? Upcoming(IReadOnlyList<AnniversaryOccurrence> anniversaries) {
        var soon = anniversaries
            .Where(item => item.DaysUntil is 0 or 1)
            .OrderBy(item => item.DaysUntil)
            .ToList();

        if (soon.Count == 0) {
            return null;
        }

        var first = soon[0];
        var title = first.DaysUntil == 0 ? "今天是个特别的日子" : "明天是个特别的日子";

        var body = first.Years > 0
            ? $"{first.Title} · 第 {first.Years} 年"
            : first.Title;

        if (soon.Count > 1) {
            body += $"，还有另外 {soon.Count - 1} 个日子";
        }

        return new PushMessage(title, body, first.Url, $"anniversary-due-{first.Id}");
    }

    #endregion
}
