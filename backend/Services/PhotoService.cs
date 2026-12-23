using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services;

/// <summary>A picture as uploaded or imported: the (already made small) image and its preview.</summary>
public record PhotoUpload(byte[] Image, byte[]? Thumb, int Width, int Height);

/// <summary>
/// Photos in entries' galleries. The browser makes each photo small (at most <see cref="MaxEdge"/> pixels on its
/// longest side, as a JPEG) and makes a preview before uploading, which also drops hidden details such as where it
/// was taken; the server checks the type and size, and keeps both encrypted with the user's key.
/// </summary>
public class PhotoService(AppDbContext db, EntryService entries)
{
    public const int MaxEdge = 1600, ThumbEdge = 480;
    public const int MaxImageBytes = 3_000_000, MaxThumbBytes = 400_000, MaxPerEntry = 50;

    public static List<PhotoDto> Dtos(IEnumerable<EntryPhoto>? photos) =>
        (photos ?? []).OrderBy(p => p.Position).ThenBy(p => p.CreatedAt).Select(p => new PhotoDto(p.Id, p.Width, p.Height)).ToList();

    /// <summary>"image/jpeg" or "image/png" from the file's first bytes, or null when it isn't one of them.</summary>
    public static string? Sniff(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 8 && b[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "image/png";
        return null;
    }

    /// <summary>Why a picture can't be kept, or null when it's fine.</summary>
    public static string? Problem(PhotoUpload p)
    {
        if (Sniff(p.Image) is null || (p.Thumb is not null && Sniff(p.Thumb) is null)) return "Photos must be JPEG or PNG pictures.";
        if (p.Image.Length > MaxImageBytes) return "That photo is too large.";
        if (p.Thumb?.Length > MaxThumbBytes) return "That photo's preview is too large.";
        return null;
    }

    /// <summary>A picture's fingerprint, keyed with the user's key so it reveals nothing about the picture.</summary>
    public static string Fingerprint(UserKey key, byte[] image) =>
        key.Hash("photo:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image)));

    private static int Edge(int v) => Math.Clamp(v, 1, 20_000);

    /// <summary>A JPEG's or PNG's width and height from its header, or null when it can't be found.</summary>
    public static (int Width, int Height)? Dimensions(byte[] b)
    {
        if (Sniff(b) == "image/png")
            return b.Length >= 24 ? (b[16] << 24 | b[17] << 16 | b[18] << 8 | b[19], b[20] << 24 | b[21] << 16 | b[22] << 8 | b[23]) : null;
        // JPEG: walk the segments to the frame header (SOF0–SOF15, except DHT, JPG and DAC).
        var i = 2;
        while (i + 9 < b.Length)
        {
            if (b[i] != 0xFF) return null;
            var marker = b[i + 1];
            if (marker == 0xFF) { i++; continue; }
            var len = b[i + 2] << 8 | b[i + 3];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                return (b[i + 7] << 8 | b[i + 8], b[i + 5] << 8 | b[i + 6]);
            if (len < 2) return null;
            i += 2 + len;
        }
        return null;
    }

    /// <summary>Adds photos to the end of an entry's gallery (a day not written in yet is made). Null if there's no such entry.</summary>
    public async Task<JournalEntry?> AddAsync(string userId, EntryRef r, IReadOnlyList<PhotoUpload> photos)
    {
        foreach (var p in photos) if (Problem(p) is { } why) throw new ArgumentException(why);
        var entry = await entries.FindOrCreateDayAsync(userId, r);
        if (entry is null) return null;
        var existing = db.Entry(entry).State == EntityState.Added ? 0 : await db.EntryPhotos.CountAsync(p => p.EntryId == entry.Id);
        if (existing + photos.Count > MaxPerEntry) throw new ArgumentException($"An entry can hold up to {MaxPerEntry} photos.");
        var last = existing == 0 ? -1 : await db.EntryPhotos.Where(p => p.EntryId == entry.Id).MaxAsync(p => p.Position);
        Attach(await entries.KeyAsync(userId), userId, entry, photos, last + 1);
        await db.SaveChangesAsync();
        await LoadAsync(entry);
        return entry;
    }

    /// <summary>Adds the photos to the entry (saved with the caller's next save), numbered from <paramref name="first"/>.</summary>
    public void Attach(UserKey key, string userId, JournalEntry entry, IEnumerable<PhotoUpload> photos, int first)
    {
        var i = first;
        foreach (var p0 in photos)
        {
            var p = p0.Width > 0 && p0.Height > 0 ? p0 : Dimensions(p0.Image) is { } d ? p0 with { Width = d.Width, Height = d.Height } : p0;
            var photo = new EntryPhoto
            {
                Entry = entry, UserId = userId, Position = i++, ContentType = Sniff(p.Image)!, Width = Edge(p.Width), Height = Edge(p.Height), Bytes = p.Image.Length,
                Hash = Fingerprint(key, p.Image),
            };
            var data = new EntryPhotoData
            {
                PhotoId = photo.Id,
                ImageEncrypted = key.EncryptBytes(p.Image, Purpose.Photo),
                ThumbEncrypted = p.Thumb is null ? "" : key.EncryptBytes(p.Thumb, Purpose.PhotoThumb),
            };
            db.EntryPhotos.Add(photo);
            db.EntryPhotoData.Add(data);
        }
    }

    /// <summary>Fills in an entry's photo listing (no pictures).</summary>
    public Task LoadAsync(JournalEntry entry) => LoadAsync(db, entry);

    /// <summary>
    /// Fills in an entry's photo and voice-note listings (no pictures or recordings). A tracked entry's photos are loaded through the change
    /// tracker: swapping in a list of untracked copies would make the next save treat its photos as removed.
    /// </summary>
    public static async Task LoadAsync(AppDbContext db, JournalEntry entry)
    {
        if (db.Entry(entry).State == EntityState.Detached)
        {
            entry.Photos = await db.EntryPhotos.AsNoTracking().Where(p => p.EntryId == entry.Id).ToListAsync();
            entry.VoiceNotes = await db.EntryVoiceNotes.AsNoTracking().Where(n => n.EntryId == entry.Id).ToListAsync();
        }
        else
        {
            await db.Entry(entry).Collection(e => e.Photos).Query().LoadAsync();
            await db.Entry(entry).Collection(e => e.VoiceNotes).Query().LoadAsync();
        }
    }

    /// <summary>A photo's picture (or preview) and its type, decrypted; null unless it's in one of the user's entries outside the Trash.</summary>
    public async Task<(byte[] Bytes, string ContentType)?> GetAsync(string userId, Guid id, bool thumb)
    {
        var mine = db.EntryPhotos.AsNoTracking()
            .Where(p => p.Id == id && p.UserId == userId && db.Entries.Any(e => e.Id == p.EntryId && e.UserId == userId));
        var key = await entries.KeyAsync(userId);
        if (thumb)
        {
            var t = await mine.Select(p => new { p.Data.ThumbEncrypted }).FirstOrDefaultAsync();
            if (t is null) return null;
            // A photo without a preview (from some imports) shows its picture instead.
            if (t.ThumbEncrypted.Length > 0) { var bytes = key.DecryptBytes(t.ThumbEncrypted, Purpose.PhotoThumb); return (bytes, Sniff(bytes) ?? "image/jpeg"); }
        }
        var row = await mine.Select(p => new { p.ContentType, p.Data.ImageEncrypted }).FirstOrDefaultAsync();
        return row is null ? null : (key.DecryptBytes(row.ImageEncrypted, Purpose.Photo), row.ContentType);
    }

    /// <summary>The pictures of these entries, in gallery order, decrypted (for exports).</summary>
    public async Task<Dictionary<Guid, List<Formats.ExportPhoto>>> PicturesAsync(string userId, UserKey key, IReadOnlyCollection<Guid> entryIds)
    {
        var result = new Dictionary<Guid, List<Formats.ExportPhoto>>();
        foreach (var chunk in entryIds.Chunk(100))
        {
            var rows = await db.EntryPhotos.AsNoTracking().Where(p => p.UserId == userId && chunk.Contains(p.EntryId))
                .OrderBy(p => p.EntryId).ThenBy(p => p.Position).ThenBy(p => p.CreatedAt)
                .Select(p => new { p.EntryId, p.ContentType, p.Width, p.Height, p.Data.ImageEncrypted }).ToListAsync();
            foreach (var r in rows)
            {
                if (!result.TryGetValue(r.EntryId, out var list)) result[r.EntryId] = list = [];
                list.Add(new Formats.ExportPhoto(key.DecryptBytes(r.ImageEncrypted, Purpose.Photo), r.ContentType, r.Width, r.Height));
            }
        }
        return result;
    }

    /// <summary>Removes a photo for good. False if it isn't the user's (or its entry is in the Trash).</summary>
    public async Task<JournalEntry?> DeleteAsync(string userId, Guid id)
    {
        var photo = await db.EntryPhotos.FirstOrDefaultAsync(p => p.Id == id && p.UserId == userId);
        if (photo is null) return null;
        var entry = await db.Entries.Include(e => e.Tags).Include(e => e.Ai).FirstOrDefaultAsync(e => e.Id == photo.EntryId && e.UserId == userId);
        if (entry is null) return null;
        db.EntryPhotos.Remove(photo);
        await db.SaveChangesAsync();
        await LoadAsync(entry);
        return entry;
    }

    /// <summary>Puts an entry's photos in the order given (every one of its photos, once). Null if there's no such entry.</summary>
    public async Task<JournalEntry?> ReorderAsync(string userId, Guid entryId, IReadOnlyList<Guid> order)
    {
        var entry = await db.Entries.Include(e => e.Tags).Include(e => e.Ai).FirstOrDefaultAsync(e => e.Id == entryId && e.UserId == userId);
        if (entry is null) return null;
        var photos = await db.EntryPhotos.Where(p => p.EntryId == entryId).ToListAsync();
        if (order.Count != photos.Count || order.Distinct().Count() != order.Count || photos.Any(p => !order.Contains(p.Id)))
            throw new ArgumentException("List each of the entry's photos once.");
        foreach (var p in photos) p.Position = order.ToList().IndexOf(p.Id);
        await db.SaveChangesAsync();
        await LoadAsync(entry);
        return entry;
    }
}
