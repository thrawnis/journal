using Journal.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Journal.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<UserPasskeyCredential> PasskeyCredentials => Set<UserPasskeyCredential>();
    public DbSet<ReauthToken> ReauthTokens => Set<ReauthToken>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<JournalEntry> Entries => Set<JournalEntry>();
    public DbSet<EntryRevision> EntryRevisions => Set<EntryRevision>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<EntryTag> EntryTags => Set<EntryTag>();
    public DbSet<EntryAiData> EntryAiData => Set<EntryAiData>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<ApplicationUser>(e =>
        {
            e.Property(u => u.Theme).HasMaxLength(10);
            e.Property(u => u.FontSize).HasMaxLength(10);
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

        b.Entity<ReauthToken>(e =>
        {
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<AuditEvent>(e => e.HasIndex(a => new { a.UserId, a.At }));

        b.Entity<JournalEntry>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.EntryDate }).IsUnique();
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

        b.Entity<EntryTag>(e =>
        {
            e.HasKey(x => new { x.EntryId, x.TagId });
            e.HasOne(x => x.Entry).WithMany(x => x.Tags).HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Tag).WithMany(t => t.Entries).HasForeignKey(x => x.TagId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.TagId);
        });
    }
}
