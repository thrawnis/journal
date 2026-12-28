namespace Journal.Services;

/// <summary>A tag on an entry. <c>Journal</c> tags (with their <c>Color</c>, and whether they're private) come first. <c>Kind</c>: topic, person, place or journal.</summary>
public record TagDto(int Id, string Name, string Source, bool Journal = false, string? Color = null, bool Private = false, string Kind = "topic");

public record EntryDto(
    Guid Id, string Date, string Content, int Version, int WordCount,
    DateTime CreatedAt, DateTime UpdatedAt,
    List<TagDto> Tags, string? Summary, bool AiStale, DateTime? AiProcessedAt, string? AiError,
    string Precision, string Period, string? Title, bool Starred = false, List<PhotoDto>? Photos = null,
    bool Blurred = false, BlurSuggestion? BlurSuggestion = null, List<VoiceNoteDto>? VoiceNotes = null);

/// <summary>A photo in an entry's gallery (the picture itself is fetched by id).</summary>
public record PhotoDto(Guid Id, int Width, int Height);
public record VoiceNoteDto(Guid Id, int Seconds, string ContentType);

public record CreateEntryRequest(string Period, string? Title, string? Content, int? Journal = null);
public record SetPeriodRequest(string Period, string? Title, bool Combine = false);

public record SaveEntryRequest(string Content, int BaseVersion);
public record SetTagsRequest(List<string> Names);
public record StarRequest(bool Starred);
public record BlurRequest(bool Blurred);
public record ShowBlurredRequest(string? ReauthToken);
public record MoodRequest(int? Mood);
