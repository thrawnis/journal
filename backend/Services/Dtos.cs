namespace Journal.Services;

/// <summary>A tag on an entry. <c>Journal</c> tags (with their <c>Color</c>) come first.</summary>
public record TagDto(int Id, string Name, string Source, bool Journal = false, string? Color = null);

public record EntryDto(
    Guid Id, string Date, string Content, int Version, int WordCount,
    DateTime CreatedAt, DateTime UpdatedAt,
    List<TagDto> Tags, string? Summary, bool AiStale, DateTime? AiProcessedAt, string? AiError,
    string Precision, string Period, string? Title, bool Starred = false, int? Mood = null);

public record CreateEntryRequest(string Period, string? Title, string? Content);
public record SetPeriodRequest(string Period, string? Title);

public record SaveEntryRequest(string Content, int BaseVersion);
public record SetTagsRequest(List<string> Names);
public record StarRequest(bool Starred);
public record MoodRequest(int? Mood);
