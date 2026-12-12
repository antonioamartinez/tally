using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tally.Web.Infrastructure.Data;
using Tally.Web.Infrastructure.Data.Audit;

namespace Tally.Web.Application;

/// <summary>Reads the audit trail that <see cref="AuditInterceptor"/> writes.</summary>
public sealed class AuditService(TallyDbContext db)
{
    public async Task<PagedResponse<AuditEntryResponse>> ListAsync(
        string? entityType, Guid? entityId, PageQuery page, CancellationToken ct)
    {
        var query = db.AuditEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(entityType))
        {
            query = query.Where(a => a.EntityType == entityType);
        }

        if (entityId is not null)
        {
            query = query.Where(a => a.EntityId == entityId);
        }

        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(a => a.Id)
            .Skip((page.SafePage - 1) * page.SafePageSize)
            .Take(page.SafePageSize)
            .ToListAsync(ct);

        var items = rows.Select(a => new AuditEntryResponse(
            a.Id,
            a.EntityType,
            a.EntityId,
            a.Action,
            a.ActorId,
            a.OccurredAtUtc,
            JsonSerializer.Deserialize<Dictionary<string, AuditChange>>(a.Changes) ?? [])).ToList();

        return new PagedResponse<AuditEntryResponse>(items, page.SafePage, page.SafePageSize, total);
    }
}
