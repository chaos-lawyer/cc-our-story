// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Web.Infrastructure;
using OurStory.Web.Infrastructure.Games;

namespace OurStory.Web.Pages;

[Authorize, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GamesModel(GameRoom rooms, TogetherService together) : PageModel {
    public async Task<IActionResult> OnGetAsync(CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not int me || await together.PairAsync(me, ct) == null)
            return NotFound();
        return Page();
    }

    public async Task<IActionResult> OnGetStateAsync(string mode, string? kind, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not int me) return Unauthorized();
        if (mode is not ("local" or "online") || kind != null && !GameRules.Valid(kind)) return BadRequest();
        Response.Headers["X-Viewer-Id"] = me.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (kind == null) {
            var lobby = await rooms.LobbyAsync(me, mode == "local", ct);
            return lobby == null ? NotFound() : new JsonResult(lobby);
        }
        return await StateAsync(me, kind, mode == "local", true, ct);
    }

    // Razor Pages 默认校验防伪令牌。所有写入都带有客户端最后看到的局号和版本。
    public async Task<IActionResult> OnPostChangeAsync(string mode, string kind,
        [FromBody] GameCommand? command, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not int me) return Unauthorized();
        if (!ModelState.IsValid || command == null || mode is not ("local" or "online") || !GameRules.Valid(kind))
            return BadRequest();
        Response.Headers["X-Viewer-Id"] = me.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var saved = await rooms.ChangeAsync(me, kind, mode == "local", command, ct);
        return await StateAsync(me, kind, mode == "local", saved, ct);
    }

    private async Task<IActionResult> StateAsync(int me, string kind, bool local, bool saved, CancellationToken ct) {
        var state = await rooms.ReadAsync(me, kind, local, ct);
        if (state == null) return NotFound();
        return new JsonResult(state) { StatusCode = saved ? StatusCodes.Status200OK : StatusCodes.Status409Conflict };
    }
}
