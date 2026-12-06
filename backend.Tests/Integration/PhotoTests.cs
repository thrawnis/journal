using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

/// <summary>Photos in entries: kept encrypted, only for their owner, with the entry in the Trash, and through every export format.</summary>
[Collection("app")]
public class PhotoTests(TestApp app)
{
    /// <summary>A tiny JPEG-shaped picture (the server checks the type and reads the size; it never decodes it).</summary>
    public static byte[] Jpeg(int width, int height, byte seed = 1) =>
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
        0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01,
        0xFF, 0xFE, 0x00, 0x03, seed, 0xFF, 0xD9,
    ];

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static Task<HttpResponseMessage> Upload(TestApp.User u, string key, byte[] image, byte[]? thumb = null, int width = 1600, int height = 1200)
    {
        var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(image), "image", "photo.jpg" },
            { new ByteArrayContent(thumb ?? image), "thumb", "thumb.jpg" },
            { new StringContent(width.ToString()), "width" },
            { new StringContent(height.ToString()), "height" },
        };
        return u.Client.PostAsync($"/api/entries/{key}/photos", form);
    }

    private static List<string> PhotoIds(JsonElement entry) =>
        entry.GetProperty("photos").EnumerateArray().Select(p => p.GetProperty("id").GetString()!).ToList();

    private static async Task<HttpResponseMessage> Import(TestApp.User u, string name, byte[] content, bool preview = false)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(content), "file", name } };
        form.Add(new StringContent(preview ? "true" : "false"), "preview");
        form.Add(new StringContent("separate"), "conflict");
        return await u.Client.PostAsync("/api/import", form);
    }

    [Fact]
    public async Task PhotosGoInAnEntrysGalleryEncryptedAndOnlyForTheirOwner()
    {
        var u = await app.NewUserAsync();
        // A day not written in yet gets an entry to hold the photo.
        var r = await Upload(u, "2025-03-01", Jpeg(1600, 1200, 1), Jpeg(480, 360, 2));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var entry = await Json(r);
        var id = Assert.Single(PhotoIds(entry));
        var photo = entry.GetProperty("photos")[0];
        Assert.Equal(1600, photo.GetProperty("width").GetInt32());
        Assert.Equal(1200, photo.GetProperty("height").GetInt32());

        // Shown in the feed and the day, though nothing is written.
        var feed = await Json(await u.Client.GetAsync("/api/entries"));
        Assert.Equal([id], PhotoIds(feed.GetProperty("entries")[0]));
        var day = await Json(await u.Client.GetAsync("/api/entries/day/2025-03-01"));
        Assert.Equal([id], PhotoIds(day[0]));

        // The picture and its preview come back as sent, never to be cached.
        var full = await u.Client.GetAsync($"/api/photos/{id}");
        Assert.Equal("image/jpeg", full.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Jpeg(1600, 1200, 1), await full.Content.ReadAsByteArrayAsync());
        Assert.Contains("no-store", full.Headers.CacheControl!.ToString());
        Assert.Equal(Jpeg(480, 360, 2), await (await u.Client.GetAsync($"/api/photos/{id}?thumb=true")).Content.ReadAsByteArrayAsync());

        // Stored encrypted: neither the picture nor its preview is in the database as sent.
        var stored = await app.WithDb(db => db.EntryPhotoData.AsNoTracking().FirstAsync(d => d.PhotoId == Guid.Parse(id)));
        Assert.DoesNotContain(Convert.ToBase64String(Jpeg(1600, 1200, 1)), stored.ImageEncrypted);

        // Nobody else can see, change or remove it.
        var other = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/photos/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.DeleteAsync($"/api/photos/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PutAsJsonAsync($"/api/entries/{entry.GetProperty("id").GetString()}/photos/order", new { ids = new[] { id } })).StatusCode);
    }

    [Fact]
    public async Task OnlyPicturesOfAManageableSizeAreKept()
    {
        var u = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(u, "2025-03-02", Encoding.UTF8.GetBytes("<svg></svg>"))).StatusCode);
        var huge = Jpeg(1600, 1200).Concat(new byte[3_100_000]).ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(u, "2025-03-02", huge, Jpeg(10, 10))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(u, "2025-03-02", Jpeg(10, 10), new byte[500_000])).StatusCode);
    }

    [Fact]
    public async Task PhotosCanBeReorderedAndRemoved()
    {
        var u = await app.NewUserAsync();
        await Upload(u, "2025-03-03", Jpeg(10, 10, 1));
        await Upload(u, "2025-03-03", Jpeg(10, 10, 2));
        var entry = await Json(await Upload(u, "2025-03-03", Jpeg(10, 10, 3)));
        var ids = PhotoIds(entry);
        Assert.Equal(3, ids.Count);
        var entryId = entry.GetProperty("id").GetString();

        var reordered = await Json(await u.Client.PutAsJsonAsync($"/api/entries/{entryId}/photos/order", new { ids = new[] { ids[2], ids[0], ids[1] } }));
        Assert.Equal([ids[2], ids[0], ids[1]], PhotoIds(reordered));
        // Every photo, once.
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PutAsJsonAsync($"/api/entries/{entryId}/photos/order", new { ids = new[] { ids[0] } })).StatusCode);

        var after = await Json(await u.Client.DeleteAsync($"/api/photos/{ids[0]}"));
        Assert.Equal([ids[2], ids[1]], PhotoIds(after));
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync($"/api/photos/{ids[0]}")).StatusCode);
    }

    [Fact]
    public async Task PhotosGoToTheTrashWithTheirEntryAndAwayWithIt()
    {
        var u = await app.NewUserAsync();
        var entry = await Json(await Upload(u, "2025-03-04", Jpeg(10, 10)));
        var id = Assert.Single(PhotoIds(entry));
        var entryId = entry.GetProperty("id").GetString();
        await u.Client.DeleteAsync($"/api/entries/{entryId}");
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync($"/api/photos/{id}")).StatusCode);

        await u.Client.PostAsync($"/api/trash/{entryId}/restore", null);
        Assert.Equal(HttpStatusCode.OK, (await u.Client.GetAsync($"/api/photos/{id}")).StatusCode);

        await u.Client.DeleteAsync($"/api/entries/{entryId}");
        await u.Client.DeleteAsync($"/api/trash/{entryId}");
        Assert.False(await app.WithDb(db => db.EntryPhotos.AnyAsync(p => p.Id == Guid.Parse(id))));
        Assert.False(await app.WithDb(db => db.EntryPhotoData.AnyAsync(p => p.PhotoId == Guid.Parse(id))));
    }

    [Theory]
    [InlineData("md")]
    [InlineData("docx")]
    [InlineData("zip")]
    [InlineData("json")]
    public async Task PhotosGoThroughEveryFormatThatCanHoldThem(string format)
    {
        var a = await app.NewUserAsync();
        await a.Client.PutAsJsonAsync("/api/entries/2025-05-01", new { content = "At the beach.", baseVersion = 0 });
        await Upload(a, "2025-05-01", Jpeg(1600, 900, 1));
        await Upload(a, "2025-05-01", Jpeg(900, 1600, 2));
        await Upload(a, "2025-05-02", Jpeg(800, 600, 3));   // a day with only a photo

        var bytes = await (await a.Client.GetAsync($"/api/export?format={format}")).Content.ReadAsByteArrayAsync();
        var b = await app.NewUserAsync();
        var result = await Json(await Import(b, $"j.{format}", bytes));
        Assert.Equal(3, result.GetProperty("photos").GetInt32());

        var day = (await Json(await b.Client.GetAsync("/api/entries/day/2025-05-01")))[0];
        Assert.Equal("At the beach.", day.GetProperty("content").GetString()!.Trim());
        var ids = PhotoIds(day);
        Assert.Equal(2, ids.Count);
        Assert.Equal(Jpeg(1600, 900, 1), await (await b.Client.GetAsync($"/api/photos/{ids[0]}")).Content.ReadAsByteArrayAsync());
        Assert.Equal(Jpeg(900, 1600, 2), await (await b.Client.GetAsync($"/api/photos/{ids[1]}")).Content.ReadAsByteArrayAsync());
        // The size is read from the picture itself.
        Assert.Equal(900, day.GetProperty("photos")[1].GetProperty("width").GetInt32());
        var only = (await Json(await b.Client.GetAsync("/api/entries/day/2025-05-02")))[0];
        Assert.Equal("", only.GetProperty("content").GetString());
        Assert.Single(PhotoIds(only));

        // Importing it again adds nothing: not the entries, nor their photos.
        var again = await Json(await Import(b, $"j.{format}", bytes));
        Assert.Equal(0, again.GetProperty("created").GetInt32());
        Assert.Equal(0, again.GetProperty("photos").GetInt32());
        Assert.Equal(2, PhotoIds((await Json(await b.Client.GetAsync("/api/entries/day/2025-05-01")))[0]).Count);
    }

    [Fact]
    public async Task PlainTextSaysThereWerePhotosAndImportsBackWithoutThatLine()
    {
        var a = await app.NewUserAsync();
        await a.Client.PutAsJsonAsync("/api/entries/2025-06-01", new { content = "Text.", baseVersion = 0 });
        await Upload(a, "2025-06-01", Jpeg(10, 10));
        var text = await (await a.Client.GetAsync("/api/export?format=txt")).Content.ReadAsStringAsync();
        Assert.Contains("Photos: 1 (not in plain-text exports", text);

        var b = await app.NewUserAsync();
        await Import(b, "j.txt", Encoding.UTF8.GetBytes(text));
        var day = (await Json(await b.Client.GetAsync("/api/entries/day/2025-06-01")))[0];
        Assert.Equal("Text.", day.GetProperty("content").GetString()!.Trim());
        Assert.Empty(PhotoIds(day));
    }

    [Fact]
    public async Task TheReviewScreenGetsPhotosAndSendsThemBackWithPreviews()
    {
        var a = await app.NewUserAsync();
        await Upload(a, "2025-07-01", Jpeg(10, 10, 9));
        var md = await (await a.Client.GetAsync("/api/export?format=md")).Content.ReadAsByteArrayAsync();
        var form = new MultipartFormDataContent { { new ByteArrayContent(md), "file", "j.md" } };
        var parsed = await Json(await a.Client.PostAsync("/api/import/parse", form));
        var photo = Assert.Single(parsed.GetProperty("days")[0].GetProperty("photos").EnumerateArray()).GetString()!;
        Assert.StartsWith("data:image/jpeg;base64,", photo);

        // Sent back (as the review screen does) with a preview, it's added once.
        var b = await app.NewUserAsync();
        var json = JsonSerializer.Serialize(new
        {
            format = "journal-export", version = 1,
            entries = new[] { new { date = "2025-07-01", content = "", photos = new[] { new { image = photo, thumb = "data:image/jpeg;base64," + Convert.ToBase64String(Jpeg(5, 5)) } } } },
        });
        var preview = await Json(await Import(b, "r.json", Encoding.UTF8.GetBytes(json), preview: true));
        Assert.Equal(1, preview.GetProperty("days")[0].GetProperty("photos").GetInt32());
        await Import(b, "r.json", Encoding.UTF8.GetBytes(json));
        var id = Assert.Single(PhotoIds((await Json(await b.Client.GetAsync("/api/entries/day/2025-07-01")))[0]));
        Assert.Equal(Jpeg(5, 5), await (await b.Client.GetAsync($"/api/photos/{id}?thumb=true")).Content.ReadAsByteArrayAsync());
    }
}
