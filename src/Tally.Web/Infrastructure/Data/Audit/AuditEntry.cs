namespace Tally.Web.Infrastructure.Data.Audit;

public enum AuditAction
{
    Created,
    Updated,
    Deleted,
}

/// <summary>
/// One change to an audited entity: who made it, when, and the values that changed. Written by
/// <see cref="AuditInterceptor"/> in the same SaveChanges call, and so the same transaction, as
/// the change itself.
/// </summary>
public sealed class AuditEntry
{
    private AuditEntry() { } // EF Core

    /// <summary>Database-assigned, so it also orders entries written in the same millisecond.</summary>
    public long Id { get; private set; }

    /// <summary>The entity's type name, such as ExpenseClaim or User.</summary>
    public string EntityType { get; private set; } = string.Empty;

    public Guid EntityId { get; private set; }
    public AuditAction Action { get; private set; }

    /// <summary>The signed-in user who made the change; null for anonymous requests and startup work.</summary>
    public Guid? ActorId { get; private set; }

    public DateTime OccurredAtUtc { get; private set; }

    /// <summary>JSON object of property name to old and new value.</summary>
    public string Changes { get; private set; } = "{}";

    public static AuditEntry Create(
        string entityType, Guid entityId, AuditAction action, Guid? actorId, DateTime occurredAtUtc, string changes) => new()
        {
            EntityType = entityType,
            EntityId = entityId,
            Action = action,
            ActorId = actorId,
            OccurredAtUtc = occurredAtUtc,
            Changes = changes,
        };
}

/// <summary>A property's value before and after a change, formatted as invariant text.</summary>
public sealed record AuditChange(string? Old, string? New);
