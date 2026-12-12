using Tally.Web.Application;
using Tally.Web.Infrastructure.Auth;

namespace Tally.Web.Api;

public static class AuditEndpoints
{
    public static RouteGroupBuilder MapAuditEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/audit", List)
            .RequireAuthorization(Policies.Approver)
            .WithTags("Audit")
            .WithSummary("Who created, changed or deleted users and claims, newest first. Filter by entityType (ExpenseClaim or User) and entityId.");

        return api;
    }

    private static Task<PagedResponse<AuditEntryResponse>> List(
        AuditService audit, string? entityType, Guid? entityId, [AsParameters] PageQuery page, CancellationToken ct) =>
        audit.ListAsync(entityType, entityId, page, ct);
}
