using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Journal.Auth;
using Journal.Services;
using Microsoft.EntityFrameworkCore;

namespace Journal.Tests.Integration;

[Collection("app")]
public class VoiceNoteTests(TestApp app)
{
    /// <summary>A tiny "recording": WebM's header and some bytes.</summary>
    internal static byte[] Webm(byte fill = 7) => [0x1A, 0x45, 0xDF, 0xA3, .. Enumerable.Repeat(fill, 200)];
    internal static byte[] Ogg(byte fill = 3) => [.. "OggS"u8.ToArray(), .. Enumerable.Repeat(fill, 120)];

    private static async Task<JsonElement> Json(HttpResponseMessage r) { r.EnsureSuccessStatusCode(); return await r.Content.ReadFromJsonAsync<JsonElement>(); }

    internal static async Task<HttpResponseMessage> AddAsync(TestApp.User u, string key, byte[] audio, int seconds = 12, string type = "audio/webm")
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(audio);
        file.Headers.ContentType = new MediaTypeHeaderValue(type);
        form.Add(file, "audio", "voice.webm");
        form.Add(new StringContent(seconds.ToString()), "seconds");
        return await u.Client.PostAsync($"/api/entries/{key}/voice", form);
    }

    [Fact]
    public async Task KeepsAVoiceNoteEncryptedAndOnlyForItsOwner()
    {
        var u = await app.NewUserAsync();
        var entry = await Json(await AddAsync(u, "2026-05-01", Webm()));   // a blank day: its entry is made
        var note = Assert.Single(entry.GetProperty("voiceNotes").EnumerateArray());
        Assert.Equal(12, note.GetProperty("seconds").GetInt32());
        Assert.Equal("audio/webm", note.GetProperty("contentType").GetString());
        var id = note.GetProperty("id").GetGuid();

        var got = await u.Client.GetAsync($"/api/voice/{id}");
        Assert.Equal(Webm(), await got.Content.ReadAsByteArrayAsync());
        Assert.Equal("no-store", got.Headers.CacheControl?.ToString());
        // Stored encrypted.
        var stored = await app.WithDb(db => db.EntryVoiceNoteData.Where(d => d.VoiceNoteId == id).Select(d => d.AudioEncrypted).FirstAsync());
        Assert.DoesNotContain(Convert.ToBase64String(Webm()), stored);

        // The feed and the day show it.
        var day = await Json(await u.Client.GetAsync("/api/entries/day/2026-05-01"));
        Assert.Single(day[0].GetProperty("voiceNotes").EnumerateArray());

        var other = await app.NewUserAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync($"/api/voice/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.DeleteAsync($"/api/voice/{id}")).StatusCode);

        // Not audio, or too many bytes: refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await AddAsync(u, "2026-05-01", Encoding.UTF8.GetBytes("not a recording"))).StatusCode);

        // In the Trash, it can't be played; restored, it's back.
        var entryId = entry.GetProperty("id").GetGuid();
        (await u.Client.DeleteAsync($"/api/entries/{entryId}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync($"/api/voice/{id}")).StatusCode);
        (await u.Client.PostAsync($"/api/trash/{entryId}/restore", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await u.Client.GetAsync($"/api/voice/{id}")).StatusCode);

        var after = await Json(await u.Client.DeleteAsync($"/api/voice/{id}"));
        Assert.Empty(after.GetProperty("voiceNotes").EnumerateArray());
        Assert.False(await app.WithDb(db => db.EntryVoiceNoteData.AnyAsync(d => d.VoiceNoteId == id)));
    }

    [Fact]
    public async Task TurnsSpeechIntoTextOnlyWithAiOn()
    {
        var u = await app.NewUserAsync();
        var entry = await Json(await AddAsync(u, "2026-05-02", Webm(9)));
        var id = entry.GetProperty("voiceNotes")[0].GetProperty("id").GetGuid();
        var calls = app.Transcriber.Calls;
        Assert.Equal(HttpStatusCode.BadRequest, (await u.Client.PostAsync($"/api/voice/{id}/transcribe", null)).StatusCode);
        Assert.Equal(calls, app.Transcriber.Calls);   // nothing was sent

        await u.Client.PutAsJsonAsync("/api/settings", new { aiEnabled = true });
        var t = await Json(await u.Client.PostAsync($"/api/voice/{id}/transcribe", null));
        Assert.Equal("words from the recording", t.GetProperty("text").GetString());

        // Dictation: the recording isn't kept.
        var form = new MultipartFormDataContent { { new ByteArrayContent(Ogg()), "audio", "d.ogg" } };
        var d = await Json(await u.Client.PostAsync("/api/ai/transcribe", form));
        Assert.Equal("words from the recording", d.GetProperty("text").GetString());
        Assert.Equal(1, await app.WithDb(db => db.EntryVoiceNotes.CountAsync(v => v.UserId == u.UserId)));

        var s = await Json(await u.Client.GetAsync("/api/settings"));
        Assert.True(s.GetProperty("transcribeConfigured").GetBoolean());
    }

    [Fact]
    public async Task GoesThroughExportsAndImportsBack()
    {
        var u = await app.NewUserAsync();
        await u.Client.PutAsJsonAsync("/api/entries/2026-04-01", new { content = "Said it out loud", baseVersion = 0 });
        await AddAsync(u, "2026-04-01", Webm(1), seconds: 65);
        await AddAsync(u, "2026-04-01", Ogg(2), seconds: 0, type: "audio/ogg");

        foreach (var format in new[] { "md", "zip", "json" })
        {
            var file = await (await u.Client.GetAsync($"/api/export?format={format}")).Content.ReadAsByteArrayAsync();
            if (format == "md") Assert.Contains("[Voice note 1:05](data:audio/webm;base64,", Encoding.UTF8.GetString(file));
            var fresh = await app.NewUserAsync();
            var form = new MultipartFormDataContent { { new ByteArrayContent(file), "file", $"journal.{format}" }, { new StringContent("append"), "conflict" }, { new StringContent("false"), "preview" } };
            var result = await Json(await fresh.Client.PostAsync("/api/import", form));
            Assert.Equal(2, result.GetProperty("voiceNotes").GetInt32());
            var day = await Json(await fresh.Client.GetAsync("/api/entries/day/2026-04-01"));
            Assert.Equal("Said it out loud", day[0].GetProperty("content").GetString()!.Trim());
            var notes = day[0].GetProperty("voiceNotes").EnumerateArray().ToList();
            Assert.Equal(2, notes.Count);
            Assert.Equal(65, notes[0].GetProperty("seconds").GetInt32());
            Assert.Equal(Webm(1), await (await fresh.Client.GetAsync($"/api/voice/{notes[0].GetProperty("id").GetGuid()}")).Content.ReadAsByteArrayAsync());
            Assert.Equal(Ogg(2), await (await fresh.Client.GetAsync($"/api/voice/{notes[1].GetProperty("id").GetGuid()}")).Content.ReadAsByteArrayAsync());

            // Importing it again adds nothing.
            var again = new MultipartFormDataContent { { new ByteArrayContent(file), "file", $"journal.{format}" }, { new StringContent("append"), "conflict" }, { new StringContent("false"), "preview" } };
            Assert.Equal(0, (await Json(await fresh.Client.PostAsync("/api/import", again))).GetProperty("voiceNotes").GetInt32());
        }

        // Plain text and Word say how many there were, and that line doesn't come back as writing.
        foreach (var format in new[] { "txt", "docx" })
        {
            var file = await (await u.Client.GetAsync($"/api/export?format={format}")).Content.ReadAsByteArrayAsync();
            if (format == "txt") Assert.Contains("Voice notes: 2 (not in plain-text or Word exports", Encoding.UTF8.GetString(file));
            var fresh = await app.NewUserAsync();
            var form = new MultipartFormDataContent { { new ByteArrayContent(file), "file", $"journal.{format}" }, { new StringContent("append"), "conflict" }, { new StringContent("false"), "preview" } };
            (await fresh.Client.PostAsync("/api/import", form)).EnsureSuccessStatusCode();
            var day = await Json(await fresh.Client.GetAsync("/api/entries/day/2026-04-01"));
            Assert.Equal("Said it out loud", day[0].GetProperty("content").GetString()!.Trim());
        }
    }
}
