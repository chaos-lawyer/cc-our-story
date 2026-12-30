// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Pacts;

public sealed class IndexModel(CouplePacts pacts, PactCare care, SiteClock clock) : PageModel {
    public int Me => User.UserId()!.Value;
    public List<LovePact> Items { get; private set; } = [];
    public List<(string Key, string Name, int Count)> Tabs { get; } = [];
    public string Filter { get; private set; } = "";
    public int Active { get; private set; }
    public int Days { get; private set; }
    public int CareCount { get; private set; }
    public int Mine { get; private set; }
    public bool Empty { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? view, CancellationToken ct) {
        if (!await pacts.AllowedAsync(Me, ct)) return Forbid();
        var rows = await pacts.RowsAsync(Me, ct);
        Empty = rows.Count == 0;
        var first = rows.SelectMany(p => p.Revisions).Select(v => v.CoSignedAt).Min();
        if (first.HasValue)
            Days = clock.Today.DayNumber - DateOnly.FromDateTime(clock.ToLocal(first.Value)).DayNumber + 1;
        CareCount = await care.PendingAsync(Me, ct);
        var open = rows.Where(p => p.ArchivedAt == null).ToList();
        Mine = open.Count(p => p.NeedsMe(Me));
        Active = open.Count(p => p.Active);
        static bool Talking(LovePact p) => p.Pending != null || p.PausedAt != null || p.ArchiveRequestedBy != null;
        Tabs.Add(("all", "全部", open.Count));
        Tabs.Add(("active", "已生效", Active));
        Tabs.Add(("talk", "待商量", open.Count(Talking)));
        Tabs.Add(("archive", "珍藏", rows.Count - open.Count));
        Filter = view is "active" or "talk" or "archive" or "mine" ? view : "all";
        var filtered = Filter switch {
            "active" => open.Where(p => p.Active),
            "talk" => open.Where(Talking),
            "mine" => open.Where(p => p.NeedsMe(Me)),
            "archive" => rows.Where(p => p.ArchivedAt.HasValue),
            _ => open.AsEnumerable()
        };
        Items = filtered.OrderByDescending(p => p.NeedsMe(Me)).ThenByDescending(p => p.ArchivedAt ?? p.Pending?.SignedAt ?? p.Current?.CoSignedAt).ToList();
        return Page();
    }
}

public static class PactDisplay {
    public static string Category(string key) => PactIdeas.Categories.GetValueOrDefault(key, key);
    public static string Status(LovePact p, int me) {
        if (p.ArchivedAt != null) return "已珍藏";
        if (p.ArchiveRequestedBy is int by) return by == me ? "等对方确认珍藏" : "邀你一起珍藏";
        if (p.Pending is { } pending) {
            if (pending.ShelvedAt != null) return "先放一放";
            var prefix = p.Current == null ? "" : "新版 · ";
            return prefix + (pending.ProposerId == me ? "等对方回应" : "等你回应");
        }
        return p.Active ? "已生效" : "已暂停";
    }
}
