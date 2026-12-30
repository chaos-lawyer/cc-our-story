// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Data;
using System.Text.RegularExpressions;

namespace OurStory.Services.Moments;

public sealed class PhotoSelectionException(string message) : Exception(message);

/// <summary>一张选图凭据只能归属一篇日记。与日记一起保存，避免先授权后保存失败。</summary>
public static partial class SynologyPictures {
    public const string Prefix = "/private/photos/";
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromDays(1);
    public static string Url(Guid id) => $"{Prefix}{id:N}";
    public static bool IsPhoto(string? url) => url?.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true;

    // 从渲染出的图片标签取引用。普通文本、代码示例、链接都不能触发授权。
    [GeneratedRegex("""<img\b[^>]*?\ssrc=["']/private/photos/(?<id>[0-9a-f]{32})["'][^>]*>""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Images();

    [GeneratedRegex("/private/photos/[0-9a-f]{32}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PhotoPaths();

    // 发生版本冲突时只复制文字，不能把旧记录的照片凭据转移到新副本。
    public static string CopyText(string? content) => PhotoPaths().Replace(content ?? "", "请重新选择群晖照片");

    public static bool HasPhotos(Moment moment) => IsPhoto(moment.CoverUrl) || Images().IsMatch(moment.ContentHtml);

    public static bool CanManage(Moment moment, int? userId) => moment.AuthorId == userId &&
        moment.Status is MomentStatus.Draft or MomentStatus.Published;

    public static bool CanView(Moment moment, MomentViewer viewer) =>
        viewer.IsOwner && (moment.Status == MomentStatus.Published || moment.Status == MomentStatus.Draft && viewer.UserId == moment.AuthorId);

    public static string Body(Moment moment, MomentViewer viewer) => CanView(moment, viewer)
        ? moment.ContentHtml
        : Images().Replace(moment.ContentHtml, "<span>仅彼此可见的照片</span>");

    public static HashSet<Guid> References(string html, string? cover) {
        var ids = Images().Matches(html)
            .Select(match => Guid.ParseExact(match.Groups["id"].Value, "N")).ToHashSet();
        if (IsPhoto(cover)) {
            if (!Guid.TryParseExact(cover![Prefix.Length..], "N", out var coverId)) {
                throw new PhotoSelectionException("群晖封面地址不正确，请重新选择。");
            }

            ids.Add(coverId);
        }

        return ids;
    }

    internal static async Task AttachAsync(OurStoryDbContext db, Moment moment, int? editorId, bool previouslyAttached,
        CancellationToken ct, Guid? draftId = null) {
        var ids = References(moment.ContentHtml, moment.CoverUrl);
        if (ids.Count == 0 && !previouslyAttached) {
            return;
        }

        if (editorId != moment.AuthorId) {
            throw new PhotoSelectionException("含群晖照片的记录只能由原作者编辑和发布。");
        }

        var references = await db.SynologyReferences
            .Where(x => x.Binding.UserId == moment.AuthorId &&
                (x.MomentId == moment.Id || (x.MomentId == null && ids.Contains(x.Id))))
            .ToListAsync(ct);

        var cutoff = DateTimeOffset.UtcNow - PendingLifetime;
        if (references.Count(x => ids.Contains(x.Id) && (x.MomentId != null ||
                (x.EditorDraftId is { } pinned ? pinned == draftId : x.CreatedAt >= cutoff))) != ids.Count) {
            throw new PhotoSelectionException("群晖照片已失效或属于其他记录，请移除后重新选择。");
        }

        foreach (var reference in references) {
            if (ids.Contains(reference.Id)) {
                reference.EditorDraftId = null;
                reference.Moment = moment;
                if (moment.Status != MomentStatus.Published) reference.ProtectedLocation = null;
            } else {
                db.SynologyReferences.Remove(reference);
            }
        }
    }
}
