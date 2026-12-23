using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>A recording as uploaded or imported, with its length in seconds (0 when unknown).</summary>
public record VoiceUpload(byte[] Audio, int Seconds);

/// <summary>Voice notes kept with entries: recorded in the browser, checked here (type, size), kept encrypted with the user's key.</summary>
public class VoiceNoteService(AppDbContext db, EntryService entries)
{
    public const int MaxBytes = 12_000_000, MaxSeconds = 600, MaxPerEntry = 20;

    public static List<VoiceNoteDto> Dtos(IEnumerable<EntryVoiceNote>? notes) =>
        (notes ?? []).OrderBy(n => n.CreatedAt).Select(n => new VoiceNoteDto(n.Id, n.Seconds, n.ContentType)).ToList();

    /// <summary>The recording's type from its first bytes, or null when it isn't a kind of audio browsers record or play.</summary>
    public static string? Sniff(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 4 && b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3) return "audio/webm";
        if (b.Length >= 4 && b[..4].SequenceEqual("OggS"u8)) return "audio/ogg";
        if (b.Length >= 12 && b[4..8].SequenceEqual("ftyp"u8)) return "audio/mp4";
        if (b.Length >= 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WAVE"u8)) return "audio/wav";
        if (b.Length >= 3 && (b[..3].SequenceEqual("ID3"u8) || (b[0] == 0xFF && (b[1] & 0xE0) == 0xE0))) return "audio/mpeg";
        return null;
    }

    public static string Extension(string contentType) => contentType switch
    {
        "audio/ogg" => ".ogg", "audio/mp4" => ".m4a", "audio/mpeg" => ".mp3", "audio/wav" => ".wav", _ => ".webm",
    };

    /// <summary>Why a recording can't be kept, or null when it's fine.</summary>
    public static string? Problem(VoiceUpload v)
    {
        if (Sniff(v.Audio) is null) return "Voice notes must be audio recordings (WebM, Ogg, MP4, MP3 or WAV).";
        if (v.Audio.Length > MaxBytes) return "That recording is too large.";
        return null;
    }

    public static string Fingerprint(UserKey key, byte[] audio) =>
        key.Hash("voice:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(audio)));

    /// <summary>Adds a voice note to an entry (a day not written in yet is made). Null if there's no such entry.</summary>
    public async Task<JournalEntry?> AddAsync(string userId, EntryRef r, VoiceUpload upload)
    {
        if (Problem(upload) is { } why) throw new ArgumentException(why);
        var entry = await entries.FindOrCreateDayAsync(userId, r);
        if (entry is null) return null;
        var existing = db.Entry(entry).State == EntityState.Added ? 0 : await db.EntryVoiceNotes.CountAsync(n => n.EntryId == entry.Id);
        if (existing >= MaxPerEntry) throw new ArgumentException($"An entry can hold up to {MaxPerEntry} voice notes.");
        Attach(await entries.KeyAsync(userId), userId, entry, [upload]);
        await db.SaveChangesAsync();
        await PhotoService.LoadAsync(db, entry);
        return entry;
    }

    /// <summary>Adds the recordings to the entry (saved with the caller's next save).</summary>
    public void Attach(UserKey key, string userId, JournalEntry entry, IEnumerable<VoiceUpload> uploads)
    {
        var at = DateTime.UtcNow;
        foreach (var v in uploads)
        {
            var note = new EntryVoiceNote
            {
                Entry = entry, UserId = userId, ContentType = Sniff(v.Audio)!, Seconds = Math.Clamp(v.Seconds, 0, 24 * 3600), Bytes = v.Audio.Length,
                Hash = Fingerprint(key, v.Audio), CreatedAt = at,
            };
            at = at.AddMilliseconds(1);   // keeps their order (the database keeps microseconds)
            db.EntryVoiceNotes.Add(note);
            db.EntryVoiceNoteData.Add(new EntryVoiceNoteData { VoiceNoteId = note.Id, AudioEncrypted = key.EncryptBytes(v.Audio, Purpose.VoiceNote) });
        }
    }

    /// <summary>A voice note's recording and type, decrypted; null unless it's in one of the user's entries (outside the Trash, not hidden).</summary>
    public async Task<(byte[] Bytes, string ContentType)?> GetAsync(string userId, Guid id)
    {
        var row = await db.EntryVoiceNotes.AsNoTracking()
            .Where(n => n.Id == id && n.UserId == userId && db.Entries.Any(e => e.Id == n.EntryId && e.UserId == userId))
            .Select(n => new { n.ContentType, n.Data.AudioEncrypted }).FirstOrDefaultAsync();
        if (row is null) return null;
        var key = await entries.KeyAsync(userId);
        return (key.DecryptBytes(row.AudioEncrypted, Purpose.VoiceNote), row.ContentType);
    }

    /// <summary>The recordings of these entries, oldest first, decrypted (for exports).</summary>
    public async Task<Dictionary<Guid, List<Formats.ExportVoiceNote>>> RecordingsAsync(string userId, UserKey key, IReadOnlyCollection<Guid> entryIds)
    {
        var result = new Dictionary<Guid, List<Formats.ExportVoiceNote>>();
        foreach (var chunk in entryIds.Chunk(50))
        {
            var rows = await db.EntryVoiceNotes.AsNoTracking().Where(n => n.UserId == userId && chunk.Contains(n.EntryId))
                .OrderBy(n => n.EntryId).ThenBy(n => n.CreatedAt)
                .Select(n => new { n.EntryId, n.ContentType, n.Seconds, n.Data.AudioEncrypted }).ToListAsync();
            foreach (var r in rows)
            {
                if (!result.TryGetValue(r.EntryId, out var list)) result[r.EntryId] = list = [];
                list.Add(new Formats.ExportVoiceNote(key.DecryptBytes(r.AudioEncrypted, Purpose.VoiceNote), r.ContentType, r.Seconds));
            }
        }
        return result;
    }

    /// <summary>Removes a voice note for good. Null if it isn't the user's (or its entry is in the Trash or hidden).</summary>
    public async Task<JournalEntry?> DeleteAsync(string userId, Guid id)
    {
        var note = await db.EntryVoiceNotes.FirstOrDefaultAsync(n => n.Id == id && n.UserId == userId);
        if (note is null) return null;
        var entry = await db.Entries.Include(e => e.Tags).Include(e => e.Ai).FirstOrDefaultAsync(e => e.Id == note.EntryId && e.UserId == userId);
        if (entry is null) return null;
        db.EntryVoiceNotes.Remove(note);
        await db.SaveChangesAsync();
        await PhotoService.LoadAsync(db, entry);
        return entry;
    }
}
