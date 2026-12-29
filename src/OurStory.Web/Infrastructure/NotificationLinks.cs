// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using OurStory.Core;
using OurStory.Core.Models;
using OurStory.Services.Notifications;
using System.Security.Cryptography;
using System.Text.Json;

namespace OurStory.Web.Infrastructure;

// 通知里不放可读的文章地址或账号。站内短消息没有详情页，
// 随链接一起保护，只有原收件人登录后方可查看，不另存消息副本。
public sealed class NotificationLinks(IDataProtectionProvider protection) : INotificationLinks {
    public sealed record Destination(string Url, string? Note);

    private ITimeLimitedDataProtector For(int userId) => protection.CreateProtector(
        "OurStory.Push.Open.v1", userId.ToString(System.Globalization.CultureInfo.InvariantCulture))
        .ToTimeLimitedDataProtector();

    public string Create(int userId, NotificationRequest request) {
        var message = request.Message;
        var item = new Destination(message.Url, request.Topic == NotificationTopic.Direct ? message.Body : null);
        return "/notice/" + For(userId).Protect(JsonSerializer.Serialize(item), TimeSpan.FromDays(7));
    }

    public Destination? Open(int userId, string token) {
        if (string.IsNullOrEmpty(token) || token.Length > 4096) return null;
        try {
            return JsonSerializer.Deserialize<Destination>(For(userId).Unprotect(token));
        } catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException) {
            return null;
        }
    }
}
