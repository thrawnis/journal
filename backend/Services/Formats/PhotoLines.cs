using System.Text.RegularExpressions;

namespace Journal.Services.Formats;

/// <summary>A photo as exported: the picture, its type and its size (for laying it out in Word).</summary>
public record ExportPhoto(byte[] Bytes, string ContentType, int Width = 0, int Height = 0)
{
    public string Extension => ContentType switch { "image/png" => ".png", _ => ".jpg" };
    public string DataUrl => $"data:{ContentType};base64,{Convert.ToBase64String(Bytes)}";
}

/// <summary>A photo read from a file (with its preview when the file gives one: only the import review screen does).</summary>
public record ImportedPhoto(byte[] Image, byte[]? Thumb = null);

/// <summary>
/// Photos written into text: an image on a line of its own, <c>![Photo](data:image/jpeg;base64,…)</c> in Markdown
/// (and in Markdown read from Word), or <c>![Photo](photos/2019-06-01-1.jpg)</c> pointing at a file in a zip.
/// Reading takes those lines out of the entry's text and keeps them as its photos; other images (such as links
/// to pictures on the web) are left alone as text.
/// </summary>
public static partial class PhotoLines
{
    [GeneratedRegex(@"^[ \t]*!\[[^\]\n]*\]\(\s*(?:<([^>\n]+)>|([^)\s]+))\s*\)[ \t]*$")] private static partial Regex ImageLine();
    [GeneratedRegex(@"^data:image/(?:jpeg|png);base64,([A-Za-z0-9+/=\s]+)$")] private static partial Regex DataUrl();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex ExtraBlankLines();

    public static string Line(string src) => src.Contains(' ') || src.Contains(')') ? $"![Photo](<{src}>)" : $"![Photo]({src})";

    /// <summary>A picture from a data URL, if it holds a JPEG or PNG.</summary>
    public static byte[]? FromDataUrl(string? url)
    {
        var m = DataUrl().Match((url ?? "").Trim());
        if (!m.Success) return null;
        try
        {
            var bytes = Convert.FromBase64String(m.Groups[1].Value);
            return PhotoService.Sniff(bytes) is null ? null : bytes;
        }
        catch (FormatException) { return null; }
    }

    /// <summary>
    /// Takes the photo lines out of an entry's Markdown. <paramref name="resolve"/> finds a picture by a link
    /// that isn't a data URL (a file next to it in a zip), or is null.
    /// </summary>
    public static (string Markdown, List<ImportedPhoto> Photos) Extract(string markdown, Func<string, byte[]?>? resolve = null)
    {
        var photos = new List<ImportedPhoto>();
        if (!markdown.Contains("!["  , StringComparison.Ordinal)) return (markdown, photos);
        var kept = new List<string>();
        var inFence = false;
        foreach (var line in markdown.Split('\n'))
        {
            if (line.TrimStart().StartsWith("```") || line.TrimStart().StartsWith("~~~")) inFence = !inFence;
            var m = inFence ? Match.Empty : ImageLine().Match(line);
            if (m.Success)
            {
                var src = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                var bytes = FromDataUrl(src)
                    ?? (resolve is not null && !src.Contains("://") && !src.StartsWith("data:") ? resolve(src) : null);
                if (bytes is not null && PhotoService.Sniff(bytes) is not null) { photos.Add(new ImportedPhoto(bytes)); continue; }
            }
            kept.Add(line);
        }
        if (photos.Count == 0) return (markdown, photos);
        var text = ExtraBlankLines().Replace(string.Join("\n", kept), "\n\n").Trim();
        return (text.Length == 0 ? "" : text + "\n", photos);
    }
}
