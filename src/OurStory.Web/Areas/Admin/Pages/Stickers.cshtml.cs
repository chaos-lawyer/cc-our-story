// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Configuration;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Areas.Admin.Pages;

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequestSizeLimit(StickerPacks.MaxTotal + 1024 * 1024)]
public sealed class StickersModel(StickerLibrary library, ConfigurationStore store) : PageModel {
    private static readonly SemaphoreSlim Decoder = new(1, 1);
    public StickerAdmin Shelf { get; private set; } = null!;
    public string? Preview { get; private set; }
    [TempData(Key = "StickerNotice")] public string? Notice { get; set; }
    [TempData(Key = "StickerWarning")] public string? Warning { get; set; }
    private FileInfo LocalPack => new(Path.Combine(store.DataDirectory, "stickers.ccstickers.zip"));
    public bool HasLocalPack => LocalPack is { Exists: true, LinkTarget: null };
    private int Me => User.UserId() ?? 0;

    public async Task<IActionResult> OnGetAsync(string? preview, CancellationToken ct) {
        if (!User.IsOwner() || await library.ManageAsync(Me, ct) is not {} shelf) return Forbid();
        Shelf = shelf;
        Preview = preview is "boy" or "girl" ? preview : null;
        return Page();
    }

    // 只接收站点数据目录中的一个固定文件，不能从表单指定文件路径。必须由主人主动导入。
    public Task<IActionResult> OnPostLocalAsync(CancellationToken ct) => ChangeAsync(async () => {
        if (LocalPack is not { Exists: true, LinkTarget: null, Length: > 0 and <= StickerPacks.MaxTotal } pack)
            throw new InvalidDataException("未找到预置表情包，或超过 24 MiB。");
        await Decoder.WaitAsync(ct);
        try {
            var bytes = new byte[pack.Length];
            await using var stream = pack.OpenRead();
            await stream.ReadExactlyAsync(bytes, ct);
            var count = await library.ImportAsync(Me, StickerPacks.Read(bytes, ct), false, ct);
            return count == 0 ? "这些版本已经导入。" : $"已添加 {count} 张预置表情，请预览后上架。";
        } catch (IOException) { throw new InvalidDataException("无法读取预置表情包。"); }
        finally { Decoder.Release(); }
    }, ct);

    public Task<IActionResult> OnPostImportAsync(List<IFormFile> files, string? label, string? variant, string? alt,
        IFormFile? cover, bool crop, bool stillOnly, bool publish, CancellationToken ct) => ChangeAsync(async () => {
        if (files.Count is 0 or > StickerPacks.MaxFiles || files.Sum(f => f.Length) + (cover?.Length ?? 0) > StickerPacks.MaxTotal)
            throw new InvalidDataException("一次请选 1 至 32 张图片，合计不超过 24 MiB。");
        var uploads = new List<StickerUpload>();
        await Decoder.WaitAsync(ct);
        try {
            if (files.Count == 1 && files[0].FileName.EndsWith(".ccstickers.zip", StringComparison.OrdinalIgnoreCase)) {
                if (cover != null || crop || stillOnly) throw new InvalidDataException("导入表情包时请保留包内封面和动态设置。");
                uploads.AddRange(StickerPacks.Read(await ImageUpload.ReadAsync(files[0], StickerPacks.MaxTotal, ct), ct));
            } else {
                if (files.Count > 1 && cover != null) throw new InvalidDataException("自选封面时一次只能导入一张图片。");
                var failed = new List<int>();
                long bytes = 0;
                for (var i = 0; i < files.Count; i++) {
                    var file = files[i];
                    var name = string.IsNullOrWhiteSpace(label) ? Path.GetFileNameWithoutExtension(file.FileName)
                        : files.Count == 1 ? label.Trim() : $"{label.Trim()} {i + 1}";
                    var description = string.IsNullOrWhiteSpace(alt) ? name : alt.Trim();
                    try {
                        StickerPacks.Validate(name, variant, description);
                        var image = await EncodeAsync(file, cover, stillOnly, crop, ct);
                        uploads.Add(new(name.Trim(), variant!, description.Trim(), image));
                        bytes += image.Poster.Length + (image.Animation?.Length ?? 0);
                    } catch (InvalidDataException) when (files.Count > 1) {
                        failed.Add(i + 1);
                    }
                    if (bytes > StickerPacks.MaxTotal) throw new InvalidDataException("转码后超过 24 MiB，请分批导入。");
                }
                if (failed.Count > 0) Warning = $"第 {string.Join("、", failed)} 张未通过，请单独导入查看原因。";
                if (uploads.Count == 0) return "没有导入新的表情。";
            }
        } finally { Decoder.Release(); }
        var count = await library.ImportAsync(Me, uploads, publish, ct);
        return count == 0 ? "这些版本已经导入，保留原有设置。" :
            $"已添加 {count} 张表情，" + (publish ? "已上架。" : "请预览后上架。");
    }, ct);

    public Task<IActionResult> OnPostSaveAsync(Guid id, int version, string? label, string? variant, string? alt, int order,
        bool publish, IFormFile? replacement, IFormFile? cover, bool crop, bool stillOnly, CancellationToken ct) =>
        ChangeAsync(async () => {
            StickerImage? image = null;
            if (replacement != null) {
                await Decoder.WaitAsync(ct);
                try { image = await EncodeAsync(replacement, cover, stillOnly, crop, ct); }
                finally { Decoder.Release(); }
            } else if (cover != null || crop || stillOnly) {
                throw new InvalidDataException("更换封面或裁切时，请同时选择新的原图。");
            }
            await library.UpdateAsync(Me, id, version, label ?? "", variant ?? "", alt ?? "", order, publish, image, ct);
            return publish ? "已保存并上架。" : "已保存，当前未上架。";
        }, ct);

    public Task<IActionResult> OnPostPublishAsync([FromForm] Dictionary<Guid, int> selected, bool? publish, CancellationToken ct) =>
        ChangeAsync(async () => {
            if (publish == null) throw new InvalidDataException("请选择上架或下架。");
            var count = await library.PublishAsync(Me, selected, publish.Value, ct);
            return count == 0 ? "选中的版本已经是这个状态。" : $"已{(publish.Value ? "上架" : "下架")} {count} 张表情。";
        }, ct);

    public Task<IActionResult> OnPostRemoveAsync(Guid id, int version, CancellationToken ct) =>
        ChangeAsync(async () => {
            await library.RemoveAsync(Me, id, version, ct);
            return "已从表情库移除。信里用过的版本仍保留。";
        }, ct);

    public Task<IActionResult> OnPostRevokeAsync(Guid asset, bool confirm, CancellationToken ct) =>
        ChangeAsync(async () => {
            if (!confirm) throw new InvalidDataException("请先确认撤下所有信里的这张图。");
            await library.RevokeAsync(Me, asset, ct);
            return "这张图已从所有信件中撤下。";
        }, ct);

    private static async Task<StickerImage> EncodeAsync(IFormFile file, IFormFile? cover, bool stillOnly,
        bool crop, CancellationToken ct) {
        var original = await ImageUpload.ReadAsync(file, StickerImages.MaxBytes, ct);
        var poster = cover == null ? null : await ImageUpload.ReadAsync(cover, StickerImages.MaxBytes, ct);
        return StickerImages.Encode(original, Path.GetExtension(file.FileName), ct, poster,
            Path.GetExtension(cover?.FileName), stillOnly, crop);
    }

    private async Task<IActionResult> ChangeAsync(Func<Task<string>> change, CancellationToken ct) {
        if (!User.IsOwner() || !await library.AllowedAsync(Me, ct)) return Forbid();
        if (!ModelState.IsValid) return BadRequest();
        try { Notice = await change(); }
        catch (InvalidDataException ex) { Warning = ex.Message; }
        catch (DbUpdateConcurrencyException) { Warning = "另一台设备刚刚修改了表情，请检查后再试。"; }
        return RedirectToPage();
    }
}
