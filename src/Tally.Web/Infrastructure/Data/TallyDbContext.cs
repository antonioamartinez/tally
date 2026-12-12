using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Tally.Domain;
using Tally.Web.Infrastructure.Auth;
using Tally.Web.Infrastructure.Data.Audit;

namespace Tally.Web.Infrastructure.Data;

/// <summary>
/// The application's unit of work. The model is provider-neutral; each database provider gets a
/// small subclass so it can keep its own migration history (see SqliteTallyDbContext and
/// PostgresTallyDbContext).
/// </summary>
public abstract class TallyDbContext(DbContextOptions options) : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<User> Users => Set<User>();
    public DbSet<ExpenseClaim> Claims => Set<ExpenseClaim>();

    /// <summary>The rate from each supported currency into the reporting base currency.</summary>
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();

    /// <summary>What each attached receipt is; the files themselves are in receipt storage.</summary>
    public DbSet<Receipt> Receipts => Set<Receipt>();

    /// <summary>
    /// Keys that sign auth cookies and antiforgery tokens. Stored in the database so sign-ins
    /// survive container restarts and work across more than one instance.
    /// </summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    /// <summary>Hashes of issued refresh tokens, with their family, expiry and use.</summary>
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    /// <summary>Who created, changed or deleted each user and claim, and when.</summary>
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // All timestamps are UTC. SQLite does not store DateTime.Kind, so restore it on read.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(user =>
        {
            user.ToTable("Users");
            user.HasKey(u => u.Id);
            user.Property(u => u.Email).HasMaxLength(256).IsRequired();
            user.HasIndex(u => u.Email).IsUnique();
            user.Property(u => u.DisplayName).HasMaxLength(100).IsRequired();
            user.Property(u => u.PasswordHash).HasMaxLength(512).IsRequired();
            user.Property(u => u.Role).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<ExpenseClaim>(claim =>
        {
            claim.ToTable("ExpenseClaims");
            claim.HasKey(c => c.Id);
            claim.Property(c => c.Description).HasMaxLength(ExpenseClaim.MaxDescriptionLength).IsRequired();
            claim.Property(c => c.Category).HasConversion<string>().HasMaxLength(20);
            claim.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
            claim.Property(c => c.ReviewNote).HasMaxLength(ExpenseClaim.MaxNoteLength);
            claim.Property(c => c.Version).IsConcurrencyToken();

            claim.ComplexProperty(c => c.Amount, money =>
            {
                money.Property(m => m.MinorUnits).HasColumnName("AmountMinorUnits");
                money.Property(m => m.Currency).HasColumnName("Currency").HasMaxLength(3).IsFixedLength();
            });

            claim.HasOne<User>().WithMany().HasForeignKey(c => c.SubmitterId).OnDelete(DeleteBehavior.Restrict);
            claim.HasOne<User>().WithMany().HasForeignKey(c => c.ReviewerId).OnDelete(DeleteBehavior.Restrict);

            // Supports "my claims, newest first" and "the review queue, oldest first".
            claim.HasIndex(c => new { c.SubmitterId, c.SubmittedAtUtc });
            claim.HasIndex(c => new { c.Status, c.SubmittedAtUtc });
        });

        modelBuilder.Entity<ExchangeRate>(rate =>
        {
            rate.ToTable("ExchangeRates");
            rate.HasKey(r => r.Currency);
            rate.Property(r => r.Currency).HasMaxLength(3).IsFixedLength();
            rate.Property(r => r.BaseCurrency).HasMaxLength(3).IsFixedLength();
            rate.Property(r => r.RateToBase).HasPrecision(18, ExchangeRate.MaxDecimalPlaces);

            // Starting values so reports work out of the box, in units of USD. They are rough
            // placeholders, not market rates: an approver sets real ones through the API.
            var seededAt = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);
            rate.HasData(
                new { Currency = "USD", BaseCurrency = "USD", RateToBase = 1m, UpdatedAtUtc = seededAt },
                new { Currency = "EUR", BaseCurrency = "USD", RateToBase = 1.10m, UpdatedAtUtc = seededAt },
                new { Currency = "GBP", BaseCurrency = "USD", RateToBase = 1.27m, UpdatedAtUtc = seededAt },
                new { Currency = "CAD", BaseCurrency = "USD", RateToBase = 0.72m, UpdatedAtUtc = seededAt },
                new { Currency = "AUD", BaseCurrency = "USD", RateToBase = 0.66m, UpdatedAtUtc = seededAt },
                new { Currency = "JPY", BaseCurrency = "USD", RateToBase = 0.0067m, UpdatedAtUtc = seededAt });
        });

        modelBuilder.Entity<Receipt>(receipt =>
        {
            receipt.ToTable("Receipts");
            receipt.HasKey(r => r.Id);
            receipt.Property(r => r.FileName).HasMaxLength(Receipt.MaxFileNameLength).IsRequired();
            receipt.Property(r => r.ContentType).HasMaxLength(50).IsRequired();
            receipt.Property(r => r.StorageKey).HasMaxLength(100).IsRequired();

            // One receipt per claim; the unique index settles two uploads racing for the same claim.
            receipt.HasIndex(r => r.ClaimId).IsUnique();
            receipt.HasOne<ExpenseClaim>().WithMany().HasForeignKey(r => r.ClaimId).OnDelete(DeleteBehavior.Restrict);
            receipt.HasOne<User>().WithMany().HasForeignKey(r => r.UploadedById).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RefreshToken>(token =>
        {
            token.ToTable("RefreshTokens");
            token.HasKey(t => t.Id);
            token.Property(t => t.TokenHash).HasMaxLength(64).IsFixedLength().IsRequired();
            token.HasIndex(t => t.TokenHash).IsUnique();
            token.HasIndex(t => t.FamilyId);
            token.HasOne<User>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AuditEntry>(audit =>
        {
            audit.ToTable("AuditEntries");
            audit.HasKey(a => a.Id);
            audit.Property(a => a.Id).ValueGeneratedOnAdd();
            audit.Property(a => a.EntityType).HasMaxLength(50).IsRequired();
            audit.Property(a => a.Action).HasConversion<string>().HasMaxLength(10);
            audit.Property(a => a.Changes).IsRequired();

            // Supports "the history of one claim or user, newest first".
            audit.HasIndex(a => new { a.EntityType, a.EntityId, a.Id });
        });
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
}

public sealed class SqliteTallyDbContext(DbContextOptions<SqliteTallyDbContext> options) : TallyDbContext(options);

public sealed class PostgresTallyDbContext(DbContextOptions<PostgresTallyDbContext> options) : TallyDbContext(options);
