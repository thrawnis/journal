using Microsoft.EntityFrameworkCore.Diagnostics;
using Journal.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Journal.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PrivateUnlock> PrivateUnlocks => Set<PrivateUnlock>();

    /// <summary>
    /// The private journals hidden in this request (set by <see cref="Services.PrivateJournalsFilter"/> for a person
    /// who hasn't shown them): their entries are left out of every query, like trashed ones. Empty outside requests
    /// (background work, which sees everything) and for controllers that need every entry (export, import).
    /// </summary>
    public int[] HiddenJournalIds { get; set; } = [];
    public DbSet<UserPasskeyCredential> PasskeyCredentials => Set<UserPasskeyCredential>();
    public DbSet<SsoLogin> SsoLogins => Set<SsoLogin>();
    public DbSet<EntryTemplate> EntryTemplates => Set<EntryTemplate>();
    public DbSet<ServerSetting> ServerSettings => Set<ServerSetting>();
    public DbSet<ReauthToken> ReauthTokens => Set<ReauthToken>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<JournalEntry> Entries => Set<JournalEntry>();
    public DbSet<EntryRevision> EntryRevisions => Set<EntryRevision>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<EntryTag> EntryTags => Set<EntryTag>();
    public DbSet<EntryAiData> EntryAiData => Set<EntryAiData>();
    public DbSet<DayRating> DayRatings => Set<DayRating>();
    public DbSet<EntryPhoto> EntryPhotos => Set<EntryPhoto>();
    public DbSet<EntryVoiceNote> EntryVoiceNotes => Set<EntryVoiceNote>();
    public DbSet<EntryVoiceNoteData> EntryVoiceNoteData => Set<EntryVoiceNoteData>();
    public DbSet<EntryPhotoData> EntryPhotoData => Set<EntryPhotoData>();

    /// <summary>Keeps each entry's PeriodEnd in step with its date and precision, wherever it's written.</summary>
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        SyncPeriodEnds();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        SyncPeriodEnds();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    private void SyncPeriodEnds()
    {
        foreach (var e in ChangeTracker.Entries<JournalEntry>())
            if (e.State is EntityState.Added or EntityState.Modified)
            {
                if (e.Entity.Precision == DatePrecision.Range) continue;   // a range's end is its own
                var end = Services.Period.Of(e.Entity).End;
                if (e.Entity.PeriodEnd != end) e.Entity.PeriodEnd = end;
            }
    }

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        // Revisions, AI data and entry tags of a trashed entry are only ever reached through the
        // entry (or deliberately, e.g. "delete AI data"), so the entry's Trash filter is enough.
        options.ConfigureWarnings(w => w.Ignore(CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning));
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<ApplicationUser>(e =>
        {
            e.Property(u => u.Theme).HasMaxLength(10);
            e.Property(u => u.FontSize).HasMaxLength(10);
            e.Property(u => u.PageWidth).HasMaxLength(10).HasDefaultValue("normal");
            e.Property(u => u.TimeZoneId).HasMaxLength(64);
            e.Property(u => u.ReminderCodeHash).HasMaxLength(64);
            e.Property(u => u.ReminderError).HasMaxLength(300);
            // The reminder job looks for people with reminders on.
            e.HasIndex(u => u.ReminderEnabled).HasFilter("\"ReminderEnabled\"");
        });

        b.Entity<RefreshToken>(e =>
        {
            e.HasIndex(r => r.TokenHash).IsUnique();
            e.HasIndex(r => new { r.UserId, r.FamilyId });
            e.HasOne(r => r.User).WithMany(u => u.RefreshTokens).HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<UserPasskeyCredential>(e =>
        {
            e.HasIndex(c => c.CredentialId).IsUnique();
            e.HasOne(c => c.User).WithMany(u => u.PasskeyCredentials).HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<SsoLogin>(e =>
        {
            e.HasIndex(l => new { l.Issuer, l.Subject }).IsUnique();
            e.HasIndex(l => l.UserId);
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(l => l.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ServerSetting>(e => { e.HasKey(s => s.Key); e.Property(s => s.Key).HasMaxLength(64); e.Property(s => s.Value).HasMaxLength(256); });

        b.Entity<EntryTemplate>(e =>
        {
            e.HasIndex(t => new { t.UserId, t.NameIndex }).IsUnique();
            e.Property(t => t.NameIndex).HasMaxLength(64);
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ReauthToken>(e =>
        {
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AuditEvent>(e => e.HasIndex(a => new { a.UserId, a.At }));

        b.Entity<JournalEntry>(e =>
        {
            // Any number of entries per day, range, month or year.
            e.HasIndex(x => new { x.UserId, x.DeletedAt }).HasFilter("\"DeletedAt\" IS NOT NULL");
            // Entries in the Trash are invisible everywhere except the Trash itself (IgnoreQueryFilters).
            // Entries in private journals not shown yet are left out the same way (HiddenJournalIds).
            e.HasQueryFilter(x => x.DeletedAt == null && (HiddenJournalIds.Length == 0 || !x.Tags.Any(t => HiddenJournalIds.Contains(t.TagId))));
            e.HasIndex(x => new { x.UserId, x.EntryDate, x.Precision });
            e.HasIndex(x => new { x.UserId, x.PeriodEnd });
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Version).IsConcurrencyToken();
        });

        // AI output lives apart from the entry, one row per entry, removed with it.
        b.Entity<EntryAiData>(e =>
        {
            e.ToTable("EntryAiData");
            e.HasOne(a => a.Entry).WithOne(x => x.Ai).HasForeignKey<EntryAiData>(a => a.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(a => a.UserId);
        });

        // Voice notes, like photos: with their entry, the recording in a table of its own.
        b.Entity<EntryVoiceNote>(e =>
        {
            e.HasOne(n => n.Entry).WithMany(x => x.VoiceNotes).HasForeignKey(n => n.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(n => n.Data).WithOne().HasForeignKey<EntryVoiceNoteData>(d => d.VoiceNoteId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(n => new { n.EntryId, n.CreatedAt });
            e.HasIndex(n => n.UserId);
        });

        // Photos go with their entry; the pictures live in a table of their own, so listing them stays light.
        b.Entity<EntryPhoto>(e =>
        {
            e.HasOne(p => p.Entry).WithMany(x => x.Photos).HasForeignKey(p => p.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(p => p.Data).WithOne().HasForeignKey<EntryPhotoData>(d => d.PhotoId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(p => new { p.EntryId, p.Position });
            e.HasIndex(p => p.UserId);
        });
        b.Entity<EntryPhotoData>(e => e.ToTable("EntryPhotoData"));
        b.Entity<EntryVoiceNoteData>(e => e.ToTable("EntryVoiceNoteData"));
        b.Entity<PrivateUnlock>(e =>
        {
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.UserId, x.FamilyId });
        });

        b.Entity<EntryRevision>(e =>
        {
            e.HasIndex(r => new { r.EntryId, r.SavedAt });
            e.HasOne(r => r.Entry).WithMany(x => x.Revisions).HasForeignKey(r => r.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.Property(r => r.Reason).HasMaxLength(10);
        });

        b.Entity<Tag>(e =>
        {
            e.HasIndex(t => new { t.UserId, t.NameIndex }).IsUnique();
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DayRating>(e =>
        {
            e.HasKey(x => new { x.UserId, x.Date });
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<EntryTag>(e =>
        {
            e.HasKey(x => new { x.EntryId, x.TagId });
            e.HasOne(x => x.Entry).WithMany(x => x.Tags).HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Tag).WithMany(t => t.Entries).HasForeignKey(x => x.TagId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.TagId);
        });
    }
}
