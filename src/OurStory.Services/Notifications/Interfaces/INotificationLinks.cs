// Licensed under the MIT License.
using OurStory.Core.Models;

namespace OurStory.Services.Notifications;

/// <summary>由 Web 层生成仅收件人可用的站内链接。</summary>
public interface INotificationLinks {
    string Create(int userId, NotificationRequest request);
}
