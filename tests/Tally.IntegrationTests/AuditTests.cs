using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tally.Domain;
using Tally.Web.Application;
using Tally.Web.Infrastructure.Auth;
using Tally.Web.Infrastructure.Data;
using Tally.Web.Infrastructure.Data.Audit;

namespace Tally.IntegrationTests;

public sealed class AuditTests(TallyAppFactory app) : IClassFixture<TallyAppFactory>
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Submitting_and_approving_a_claim_records_who_did_each_and_what_changed()
    {
        var employeeUser = await app.CreateUserAsync();
        var approverUser = await app.CreateUserAsync(UserRole.Approver);
        var employee = await app.ClientForAsync(employeeUser);
        var approver = await app.ClientForAsync(approverUser);
        var claim = await Submit(employee);

        await (await approver.PostAsJsonAsync($"/api/claims/{claim.Id}/approve", new { note = "Thanks" }, Ct))
            .ShouldHaveStatusAsync(HttpStatusCode.OK);

        var history = await History(approver, claim.Id);

        Assert.Equal([AuditAction.Updated, AuditAction.Created], history.Select(e => e.Action));
        var (approved, created) = (history[0], history[1]);

        Assert.Equal(employeeUser.Id, created.ActorId);
        Assert.Equal(new AuditChange(null, "2500"), created.Changes["Amount.MinorUnits"]);
        Assert.Equal(new AuditChange(null, "USD"), created.Changes["Amount.Currency"]);
        Assert.Equal(new AuditChange(null, "Submitted"), created.Changes["Status"]);

        Assert.Equal(approverUser.Id, approved.ActorId);
        Assert.Equal(new AuditChange("Submitted", "Approved"), approved.Changes["Status"]);
        Assert.Equal(new AuditChange(null, "Thanks"), approved.Changes["ReviewNote"]);
        Assert.Equal(new AuditChange(null, approverUser.Id.ToString()), approved.Changes["ReviewerId"]);
        Assert.DoesNotContain("Description", approved.Changes.Keys);
        Assert.DoesNotContain("Version", approved.Changes.Keys);
        Assert.True(approved.OccurredAtUtc >= created.OccurredAtUtc);
    }

    [Fact]
    public async Task A_change_that_loses_a_concurrency_race_leaves_no_audit_entry()
    {
        var employee = await app.ClientForAsync(await app.CreateUserAsync());
        var approverUser = await app.CreateUserAsync(UserRole.Approver);
        var approver = await app.ClientForAsync(approverUser);
        var claim = await Submit(employee);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TallyDbContext>();
        await db.Claims.SingleAsync(c => c.Id == claim.Id, Ct);

        await (await approver.PostAsJsonAsync($"/api/claims/{claim.Id}/approve", new { }, Ct)).ShouldHaveStatusAsync(HttpStatusCode.OK);

        var lost = await scope.ServiceProvider.GetRequiredService<ClaimService>().RejectAsync(
            new CurrentUser(Guid.NewGuid(), UserRole.Approver), claim.Id, "No receipt", Ct);
        Assert.Equal("claim.concurrent_update", lost.Error?.Code);

        var history = await History(approver, claim.Id);
        Assert.Equal([AuditAction.Updated, AuditAction.Created], history.Select(e => e.Action));
        Assert.Equal("Approved", history[0].Changes["Status"].New);
    }

    [Fact]
    public async Task Password_hashes_never_reach_the_audit_trail()
    {
        var approver = await app.ClientForAsync(await app.CreateUserAsync(UserRole.Approver));
        var email = $"{Guid.NewGuid():N}@example.test";
        await (await app.CreateClient().PostAsJsonAsync(
            "/api/auth/register", new { email, displayName = "New Person", password = "a-long-enough-password" }, Ct))
            .ShouldHaveStatusAsync(HttpStatusCode.OK);
        var userId = await app.WithDbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct));

        var created = Assert.Single(await History(approver, userId, "User"));

        // Self-registration is anonymous, so there is no actor.
        Assert.Null(created.ActorId);
        Assert.Equal(new AuditChange(null, email), created.Changes["Email"]);
        Assert.Equal(new AuditChange(null, AuditInterceptor.Redacted), created.Changes["PasswordHash"]);
        var stored = await app.WithDbAsync(db => db.AuditEntries.Where(a => a.EntityId == userId).Select(a => a.Changes).SingleAsync(Ct));
        var hash = await app.WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.PasswordHash).SingleAsync(Ct));
        Assert.DoesNotContain(hash, stored);
    }

    [Fact]
    public async Task Deletes_are_recorded_with_the_values_that_were_removed()
    {
        var approver = await app.ClientForAsync(await app.CreateUserAsync(UserRole.Approver));
        var leaver = await app.CreateUserAsync();

        await app.WithDbAsync(async db =>
        {
            db.Users.Remove(await db.Users.SingleAsync(u => u.Id == leaver.Id, Ct));
            return await db.SaveChangesAsync(Ct);
        });

        var history = await History(approver, leaver.Id, "User");
        Assert.Equal([AuditAction.Deleted, AuditAction.Created], history.Select(e => e.Action));
        Assert.Equal(new AuditChange(leaver.Email, null), history[0].Changes["Email"]);
        Assert.Null(history[0].ActorId);
    }

    [Fact]
    public async Task Only_approvers_can_read_the_audit_trail()
    {
        var employee = await app.ClientForAsync(await app.CreateUserAsync());

        var response = await employee.GetAsync("/api/audit", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private async Task<List<AuditEntryResponse>> History(HttpClient client, Guid entityId, string entityType = "ExpenseClaim")
    {
        var response = await client.GetAsync($"/api/audit?entityType={entityType}&entityId={entityId}", Ct);
        return (await response.ReadAsync<PagedResponse<AuditEntryResponse>>(HttpStatusCode.OK)).Items.ToList();
    }

    private async Task<ClaimResponse> Submit(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/claims", new
        {
            description = "Taxi",
            category = "Travel",
            amount = 25m,
            currency = "USD",
            incurredOn = Today,
        }, Ct);
        return await response.ReadAsync<ClaimResponse>(HttpStatusCode.Created);
    }
}
