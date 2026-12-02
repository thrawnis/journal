using Journal.Data;
using Journal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Journal.Controllers;

[ApiController]
[Authorize]
[Route("api/search")]
public class SearchController(SearchService search) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] string? q, [FromQuery] string? from, [FromQuery] string? to,
        [FromQuery] string? tags, [FromQuery] string sort = "date")
    {
        DateOnly? f = null, t = null;
        if (!string.IsNullOrEmpty(from)) { if (!EntriesController.TryDate(from, out var d)) return Problem400("Dates look like 2026-12-02."); f = d; }
        if (!string.IsNullOrEmpty(to)) { if (!EntriesController.TryDate(to, out var d)) return Problem400("Dates look like 2026-12-02."); t = d; }
        var tagIds = (tags ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out var i) ? i : -1).Where(i => i > 0).ToList();
        if (string.IsNullOrWhiteSpace(q) && f is null && t is null && tagIds.Count == 0)
            return Ok(new SearchResponse([], 0, false));
        return Ok(await search.SearchAsync(UserId, q, f, t, tagIds, sort == "relevance" ? "relevance" : "date"));
    }
}
