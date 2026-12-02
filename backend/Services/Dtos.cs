namespace Journal.Services;

public record TagDto(int Id, string Name, string Source);

public record EntryDto(
    Guid Id, string Date, string Content, int Version, int WordCount,
    DateTime CreatedAt, DateTime UpdatedAt,
    List<TagDto> Tags, string? Summary, bool AiStale, DateTime? AiProcessedAt, string? AiError);

public record SaveEntryRequest(string Content, int BaseVersion);
public record SetTagsRequest(List<string> Names);
