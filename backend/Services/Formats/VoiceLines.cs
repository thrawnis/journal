using System.Text.RegularExpressions;

namespace Journal.Services.Formats;

/// <summary>A voice note as exported: the recording, its type and its length in seconds (0 when unknown).</summary>
public record ExportVoiceNote(byte[] Bytes, string ContentType, int Seconds = 0)
{
    public string Extension => VoiceNoteService.Extension(ContentType);
    public string DataUrl => $"data:{ContentType};base64,{Convert.ToBase64String(Bytes)}";
}

/// <summary>A voice note read from a file.</summary>
public record ImportedVoiceNote(byte[] Audio, int Seconds = 0);

/// <summary>
/// Voice notes written into text, a link on a line of its own: <c>[Voice note 1:05](data:audio/webm;base64,…)</c> in Markdown,
/// or <c>[Voice note 1:05](voice/2019-06-01-1.webm)</c> pointing at a file in a zip. Reading takes those lines out of the
/// entry's text and keeps them as its voice notes. Plain text and Word can't hold recordings: they say how many there
/// were in a line that reading drops (<see cref="Note"/>).
/// </summary>
public static partial class VoiceLines
{
    [GeneratedRegex(@"^[ \t]*\[Voice note(?: (\d{1,3}):(\d{2}))?\]\(\s*(?:<([^>\n]+)>|([^)\s]+))\s*\)[ \t]*$")] private static partial Regex VoiceLine();
    [GeneratedRegex(@"^data:audio/[a-z0-9.+-]+(?:;[a-z]+=[^;,]+)*;base64,([A-Za-z0-9+/=\s]+)$")] private static partial Regex DataUrl();
    [GeneratedRegex(@"(?m)^[ \t]*Voice notes: \d+ \(not in plain-text or Word exports[^\n]*\)[ \t]*$\n?")] private static partial Regex NoteLine();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex ExtraBlankLines();

    public static string Length(int seconds) => seconds > 0 ? $" {seconds / 60}:{seconds % 60:00}" : "";

    public static string Line(string src, int seconds) =>
        src.Contains(' ') || src.Contains(')') ? $"[Voice note{Length(seconds)}](<{src}>)" : $"[Voice note{Length(seconds)}]({src})";

    /// <summary>What plain text and Word say instead of the recordings.</summary>
    public static string Note(int count) => $"Voice notes: {count} (not in plain-text or Word exports; export as Markdown, zip or JSON to keep them)";

    /// <summary>Takes out the line plain text and Word write in place of voice notes.</summary>
    public static string WithoutNote(string markdown)
    {
        if (!markdown.Contains("Voice notes: ", StringComparison.Ordinal)) return markdown;
        var text = ExtraBlankLines().Replace(NoteLine().Replace(markdown, ""), "\n\n").TrimEnd();
        return text.Length == 0 ? "" : text + "\n";
    }

    /// <summary>A recording from a data URL, if it holds audio of a kind voice notes keep.</summary>
    public static byte[]? FromDataUrl(string? url)
    {
        var m = DataUrl().Match((url ?? "").Trim());
        if (!m.Success) return null;
        try
        {
            var bytes = Convert.FromBase64String(m.Groups[1].Value);
            return VoiceNoteService.Sniff(bytes) is null ? null : bytes;
        }
        catch (FormatException) { return null; }
    }

    /// <summary>Takes the voice-note lines out of an entry's Markdown. <paramref name="resolve"/> finds a recording by a link that isn't a data URL (a file in a zip).</summary>
    public static (string Markdown, List<ImportedVoiceNote> Notes) Extract(string markdown, Func<string, byte[]?>? resolve = null)
    {
        var notes = new List<ImportedVoiceNote>();
        if (!markdown.Contains("[Voice note", StringComparison.Ordinal)) return (markdown, notes);
        var kept = new List<string>();
        var inFence = false;
        foreach (var line in markdown.Split('\n'))
        {
            if (line.TrimStart().StartsWith("```") || line.TrimStart().StartsWith("~~~")) inFence = !inFence;
            var m = inFence ? Match.Empty : VoiceLine().Match(line);
            if (m.Success)
            {
                var src = m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value;
                var bytes = FromDataUrl(src)
                    ?? (resolve is not null && !src.Contains("://") && !src.StartsWith("data:") ? resolve(src) : null);
                if (bytes is not null && VoiceNoteService.Sniff(bytes) is not null)
                {
                    var seconds = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) * 60 + int.Parse(m.Groups[2].Value) : 0;
                    notes.Add(new ImportedVoiceNote(bytes, seconds));
                    continue;
                }
            }
            kept.Add(line);
        }
        if (notes.Count == 0) return (markdown, notes);
        var text = ExtraBlankLines().Replace(string.Join("\n", kept), "\n\n").Trim();
        return (text.Length == 0 ? "" : text + "\n", notes);
    }
}
