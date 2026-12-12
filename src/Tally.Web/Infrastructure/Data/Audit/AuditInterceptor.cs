using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Tally.Domain;
using Tally.Web.Infrastructure.Auth;

namespace Tally.Web.Infrastructure.Data.Audit;

/// <summary>
/// Adds an <see cref="AuditEntry"/> for every user and claim that a SaveChanges call creates,
/// updates or deletes. The entries are saved with the change, so a change that fails to save
/// (a lost concurrency race, say) leaves no audit entry behind, and one that succeeds always has one.
/// </summary>
public sealed class AuditInterceptor(IHttpContextAccessor http, TimeProvider clock) : SaveChangesInterceptor
{
    public const string Redacted = "(redacted)";

    private static readonly HashSet<string> SecretProperties = [nameof(User.PasswordHash)];

    // Changes on every transition and means nothing to a reader of the trail.
    private static readonly HashSet<string> SkippedProperties = [nameof(ExpenseClaim.Version)];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        AddEntries(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        AddEntries(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void AddEntries(DbContext? context)
    {
        if (context is not TallyDbContext db)
        {
            return;
        }

        var changed = db.ChangeTracker.Entries()
            .Where(e => e.Entity is User or ExpenseClaim)
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();
        if (changed.Count == 0)
        {
            return;
        }

        var actor = ActorId();
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var entry in changed)
        {
            var changes = Changes(entry);
            if (entry.State == EntityState.Modified && changes.Count == 0)
            {
                continue;
            }

            db.AuditEntries.Add(AuditEntry.Create(
                entry.Metadata.ClrType.Name,
                (Guid)entry.Property("Id").CurrentValue!,
                entry.State switch
                {
                    EntityState.Added => AuditAction.Created,
                    EntityState.Deleted => AuditAction.Deleted,
                    _ => AuditAction.Updated,
                },
                actor,
                now,
                JsonSerializer.Serialize(changes)));
        }
    }

    private Guid? ActorId() =>
        Guid.TryParse(http.HttpContext?.User.FindFirstValue(TallyClaimTypes.Subject), out var id) ? id : null;

    private static SortedDictionary<string, AuditChange> Changes(EntityEntry entry)
    {
        var properties = entry.Properties
            .Where(p => !p.Metadata.IsPrimaryKey())
            .Select(p => (Name: p.Metadata.Name, Property: p))
            .Concat(entry.ComplexProperties.SelectMany(c => c.Properties
                .Select(p => (Name: $"{c.Metadata.Name}.{p.Metadata.Name}", Property: p))));

        var changes = new SortedDictionary<string, AuditChange>(StringComparer.Ordinal);
        foreach (var (name, property) in properties)
        {
            if (SkippedProperties.Contains(name))
            {
                continue;
            }

            var (oldValue, newValue) = entry.State switch
            {
                EntityState.Added => (null, Format(property.CurrentValue)),
                EntityState.Deleted => (Format(property.OriginalValue), null),
                _ => (Format(property.OriginalValue), Format(property.CurrentValue)),
            };

            if (entry.State == EntityState.Modified && oldValue == newValue)
            {
                continue;
            }

            changes[name] = SecretProperties.Contains(name)
                ? new AuditChange(oldValue is null ? null : Redacted, newValue is null ? null : Redacted)
                : new AuditChange(oldValue, newValue);
        }

        return changes;
    }

    private static string? Format(object? value) => value switch
    {
        null => null,
        DateTime d => d.ToString("O", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("O", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };
}
