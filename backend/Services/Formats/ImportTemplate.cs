namespace Journal.Services.Formats;

/// <summary>
/// Downloadable examples of the structure the importer reads. They're made by
/// the exporter itself, so a template always imports back; the example days
/// explain the format in their own text.
/// </summary>
public static class ImportTemplate
{
    public static IReadOnlyList<ExportEntry> Entries()
    {
        var at = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        return
        [
            new(new DateOnly(2025, 6, 1),
                "This is an example of an entry without an exact day. A heading with only a month and year (*June 2025*) " +
                "or only a year (*2025*) starts one; anything after a dash is its title, like *Example: a month entry* above.\n\n" +
                "When you import, entries like these are pointed out so you can check their dates.\n",
                [], null, at, at, Models.DatePrecision.Month, "Example: a month entry"),
            new(new DateOnly(2025, 8, 4),
                "This is an example of an entry that covers several days, like a trip. Its heading gives the range of dates " +
                "(*August 4–8, 2025*), and anything after a dash is its title.\n",
                [], null, at, at, Models.DatePrecision.Range, "Example: a trip", End: new DateOnly(2025, 8, 8)),
            new(new DateOnly(2026, 1, 1),
                "This is an example day. Replace these example days with your own, or delete them.\n\n" +
                "**How it works:** each day starts with a heading that is just its date, like the one above. " +
                "Everything under it, up to the next date heading, is that day's entry.\n\n" +
                "Dates can be written like *Thursday, January 1, 2026*, *January 1, 2026*, *1 January 2026* or *2026-01-01*.\n",
                ["example"], null, at, at),
            new(new DateOnly(2026, 1, 2),
                "The lines just under a date can list the day's tags, like *Tags: example, family* above, and the journals it belongs in, " +
                "like *Journals: Personal*. Both are optional.\n\n" +
                "Formatting comes across too:\n\n" +
                "- **bold**, *italic*, <u>underline</u> and ~~strike~~\n- bulleted and numbered lists\n- [x] checklists\n\n" +
                "> Quotes, and [links](https://example.com).\n",
                ["example", "family"], null, at, at, Journals: [new JournalRef("Personal")]),
            new(new DateOnly(2026, 1, 3),
                "Days can be in any order. A date can appear more than once: each becomes its own entry for that day.\n\n" +
                "A day can also be starred and rated from 1 to 5, with lines like *Starred: yes* and *Mood: 4/5* above. Both are optional.\n\n" +
                "When you import, you'll see every day first and can fix anything before it's saved.\n",
                [], null, at, at, Starred: true, Mood: 4),
        ];
    }

    public static (byte[] bytes, string contentType, string fileName)? Make(string format)
    {
        var entries = Entries();
        var options = new ExportOptions(IncludeTags: true, IncludeSummaries: false);
        return format.ToLowerInvariant() switch
        {
            "md" or "markdown" => (System.Text.Encoding.UTF8.GetBytes(JournalExport.Markdown(entries, options)), "text/markdown; charset=utf-8", "journal-import-template.md"),
            "docx" or "word" => (JournalExport.Docx(entries, options), "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "journal-import-template.docx"),
            "txt" => (System.Text.Encoding.UTF8.GetBytes(JournalExport.PlainText(entries, options)), "text/plain; charset=utf-8", "journal-import-template.txt"),
            "json" => (JournalExport.Json(entries, options), "application/json", "journal-import-template.json"),
            _ => null,
        };
    }
}
