using System.Text.Json;
using Journal.Auth;
using Microsoft.EntityFrameworkCore;
using Journal.Data;
using Journal.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Journal.Controllers;

[ApiController]
[Authorize]
[Route("api/search")]
public class SearchController(SearchService search, AppDbContext db, EntryService entries) : ApiControllerBase
{
    public const int MaxSaved = 30;
    public record SavedSearch(string Name, string Query);

    /// <summary>The user's saved searches (a name and the search's query string). Stored encrypted.</summary>
    [HttpGet("saved")]
    public async Task<IActionResult> Saved()
    {
        var enc = await db.Users.Where(u => u.Id == UserId).Select(u => u.SavedSearchesEncrypted).FirstAsync();
        return Ok(Decode((await entries.KeyAsync(UserId)).DecryptOrNull(enc, Purpose.SavedSearches)));
    }

    [HttpPut("saved")]
    public async Task<IActionResult> SetSaved(List<SavedSearch> list)
    {
        if (list.Count > MaxSaved) return Problem400($"You can save up to {MaxSaved} searches.");
        var clean = list.Select(s => new SavedSearch(EntryService.NormalizeTitle(s.Name), (s.Query ?? "").Trim()))
            .Where(s => s.Name.Length > 0 && s.Query.Length is > 0 and <= 2000).DistinctBy(s => s.Name.ToLowerInvariant()).ToList();
        var u = await db.Users.FirstAsync(x => x.Id == UserId);
        u.SavedSearchesEncrypted = clean.Count == 0 ? null : (await entries.KeyAsync(UserId)).Encrypt(JsonSerializer.Serialize(clean), Purpose.SavedSearches);
        await db.SaveChangesAsync();
        return Ok(clean);
    }

    private static List<SavedSearch> Decode(string? json)
    {
        if (json is null) return [];
        try { return JsonSerializer.Deserialize<List<SavedSearch>>(json) ?? []; } catch (JsonException) { return []; }
    }

    [HttpGet]
    public async Task<IActionResult> Search([FromQuery] string? q, [FromQuery] string? from, [FromQuery] string? to,
        [FromQuery] string? tags, [FromQuery] string sort = "date",
        [FromQuery] bool starred = false, [FromQuery] int? moodMin = null, [FromQuery] int? moodMax = null, [FromQuery] string? kind = null, [FromQuery] bool noSummary = false)
    {
        if (moodMin is < EntryService.MinMood or > EntryService.MaxMood || moodMax is < EntryService.MinMood or > EntryService.MaxMood) return Problem400("Ratings go from 1 to 5.");
        if (kind is not (null or "" or "all" or "days" or "periods")) return Problem400("kind is days or periods.");
        var filters = new SearchFilters(starred, moodMin, moodMax, kind, noSummary);
        DateOnly? f = null, t = null;
        if (!string.IsNullOrEmpty(from)) { if (!EntriesController.TryDate(from, out var d)) return Problem400("Dates look like 2026-12-02."); f = d; }
        if (!string.IsNullOrEmpty(to)) { if (!EntriesController.TryDate(to, out var d)) return Problem400("Dates look like 2026-12-02."); t = d; }
        var tagIds = (tags ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.TryParse(s, out var i) ? i : -1).Where(i => i > 0).ToList();
        if (string.IsNullOrWhiteSpace(q) && f is null && t is null && tagIds.Count == 0 && !filters.Any)
            return Ok(new SearchResponse([], 0, false));
        return Ok(await search.SearchAsync(UserId, q, f, t, tagIds, sort == "relevance" ? "relevance" : "date", filters));
    }
}
