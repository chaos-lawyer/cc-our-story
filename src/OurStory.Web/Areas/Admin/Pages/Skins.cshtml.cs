// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Web.Infrastructure;
using System.Text.Json;

namespace OurStory.Web.Areas.Admin.Pages;

[RequestSizeLimit(SkinPackage.Limit + 1024 * 128)]
public sealed class SkinsModel(SkinLibrary library) : PageModel {
    private static readonly SemaphoreSlim Decoder = new(1,1);
    public List<SkinEdition> Items { get; private set; } = [];
    public SkinPreferences Preferences { get; private set; } = new();
    [TempData] public string? ErrorText { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) {
        if (User.UserId() is not int viewer) return NotFound();
        Items = await library.Owned(viewer,ct);
        Preferences = await library.Read(viewer,ct);
        return Page();
    }
    public static string Title(SkinEdition item) {
        try { return JsonSerializer.Deserialize<SkinManifest>(item.Manifest,SkinManifest.Json)?.Name ?? item.Key; }
        catch (JsonException) { return item.Key; }
    }
    public string Uses(string id) {
        var names = Preferences.Rules.Where(r => r.Value == id)
            .Select(r => ChineseAlmanac.FestivalNames.GetValueOrDefault(r.Key)).ToList();
        if (Preferences.Mode == "fixed" && Preferences.Fixed == id)
            names.Add(Preferences.KeepFestivalAuto ? "日常固定" : "固定使用");
        return names.Count > 0 ? string.Join("、",names) : "尚未指定";
    }

    public async Task<IActionResult> OnPostImportAsync(IFormFile? package,string? title,string? light,string? dark,
        string? festival,string? position,bool share,CancellationToken ct) {
        if (User.UserId() is not int viewer) return NotFound();
        try {
            if (package == null || !ModelState.IsValid) throw new InvalidDataException("请选择一个皮肤包或一张图片。");
            await Decoder.WaitAsync(ct);
            try {
                var bytes = await ImageUpload.ReadAsync(package,SkinPackage.Limit,ct);
                var data = SkinPackage.Parse(bytes,package.FileName,title,light,dark,festival,position);
                TempData["Flash"] = await library.Install(viewer,data,share,ct);
            } finally { Decoder.Release(); }
        } catch (InvalidDataException ex) { ErrorText = ex.Message; }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostChangeAsync(Guid id,int revision,string operation,string? alias,bool shared,
        bool enabled,bool confirm,CancellationToken ct) {
        if (User.UserId() is not int viewer) return NotFound();
        try {
            if (!ModelState.IsValid || (operation == "remove" && !confirm))
                throw new InvalidDataException("请检查信息，卸载前需要勾选确认。");
            await library.Change(viewer,id,revision,operation,alias,shared,enabled,ct);
            TempData["Flash"] = operation switch {
                "remove" => "已卸载这款皮肤及其历史版本。",
                "rollback" => "已切换到保留的版本。",
                _ => "皮肤设置已更新。"
            };
        } catch (InvalidDataException ex) { ErrorText = ex.Message; }
        return RedirectToPage();
    }
}
