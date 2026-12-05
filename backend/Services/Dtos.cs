namespace Journal.Services;

public record TagDto(int Id, string Name, string Source);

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
