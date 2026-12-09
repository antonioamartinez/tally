using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using Tally.Domain;
using Tally.Web.Application;
using Tally.Web.Infrastructure.Auth;
using Tally.Web.Infrastructure.Data;

namespace Tally.IntegrationTests;

/// <summary>One app instance whose spans and metrics are kept in memory.</summary>
public sealed class TelemetryApp : IAsyncDisposable
{
    public TelemetryApp() => App = new TallyAppFactory { Telemetry = Capture };

    public TelemetryCapture Capture { get; } = new();

    public TallyAppFactory App { get; }

    public ValueTask DisposeAsync() => App.DisposeAsync();
}

public sealed class TelemetryTests(TelemetryApp fixture) : IClassFixture<TelemetryApp>
{
    private const string EfCoreSource = "OpenTelemetry.Instrumentation.EntityFrameworkCore";
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private TallyAppFactory App => fixture.App;
    private TelemetryCapture Capture => fixture.Capture;
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_approval_is_traced_from_the_request_down_to_the_database()
    {
        var employee = await App.ClientForAsync(await App.CreateUserAsync());
        var approver = await App.ClientForAsync(await App.CreateUserAsync(UserRole.Approver));
        var claim = await SubmitAsync(employee);
        var traceId = ActivityTraceId.CreateRandom();

        const string note = "note-value-that-must-not-reach-traces";

        var response = await approver.SendAsync(Traced(HttpMethod.Post, $"/api/claims/{claim.Id}/approve", traceId, new { note }), Ct);

        await response.ShouldHaveStatusAsync(HttpStatusCode.OK);
        var spans = await Capture.TraceAsync(traceId, Ct);
        var server = Assert.Single(spans, s => s.Kind == ActivityKind.Server);
        Assert.Equal("/api/claims/{id:guid}/approve", server.GetTagItem("http.route"));

        var useCase = Assert.Single(spans, s => s.Source.Name == "Tally");
        Assert.Equal("claim.approve", useCase.OperationName);
        Assert.Equal(server.SpanId, useCase.ParentSpanId);
        Assert.Equal(claim.Id.ToString(), useCase.GetTagItem("tally.claim.id"));
        Assert.Equal("approved", useCase.GetTagItem("tally.claim.outcome"));
        Assert.Equal(ActivityStatusCode.Unset, useCase.Status);

        // The read and the versioned update both run inside the use case span.
        var queries = spans.Where(s => s.Source.Name == EfCoreSource && s.ParentSpanId == useCase.SpanId).ToList();
        Assert.True(queries.Count >= 2, $"Expected the claim's read and update under claim.approve, found {queries.Count} database spans.");
        Assert.All(queries, q => Assert.Equal(ActivityKind.Client, q.Kind));

        // SQL text is recorded, parameter values are not. Every app instance alive in the test
        // process listens to EF Core, so the text can sit on a nested duplicate of the span;
        // look across the whole trace.
        var sql = spans
            .Where(s => s.Source.Name == EfCoreSource)
            .Select(s => (s.GetTagItem("db.statement") ?? s.GetTagItem("db.query.text")) as string)
            .OfType<string>()
            .ToList();
        Assert.Contains(sql, text => text.Contains("UPDATE", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(spans.SelectMany(s => s.TagObjects), tag => tag.Value?.ToString()?.Contains(note, StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task A_refused_transition_puts_its_error_code_on_the_span_and_the_trace_id_in_the_response()
    {
        var approver = await App.ClientForAsync(await App.CreateUserAsync(UserRole.Approver));
        var claim = await SubmitAsync(approver);
        var traceId = ActivityTraceId.CreateRandom();

        var response = await approver.SendAsync(Traced(HttpMethod.Post, $"/api/claims/{claim.Id}/approve", traceId, new { }), Ct);

        await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "claim.self_review");
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Contains(traceId.ToHexString(), problem.RootElement.GetProperty("traceId").GetString());

        var useCase = Assert.Single(await Capture.TraceAsync(traceId, Ct), s => s.Source.Name == "Tally");
        Assert.Equal(ActivityStatusCode.Error, useCase.Status);
        Assert.Equal("claim.self_review", useCase.GetTagItem("tally.error.code"));
        Assert.Equal("claim.self_review", useCase.GetTagItem("error.type"));
    }

    [Fact]
    public async Task Health_checks_are_not_traced()
    {
        var client = App.CreateClient();
        var healthTrace = ActivityTraceId.CreateRandom();
        var otherTrace = ActivityTraceId.CreateRandom();

        await (await client.SendAsync(Traced(HttpMethod.Get, "/health", healthTrace), Ct)).ShouldHaveStatusAsync(HttpStatusCode.OK);
        await client.SendAsync(Traced(HttpMethod.Get, "/openapi/v1.json", otherTrace), Ct);

        // Once a later request's trace has arrived, and a moment more, the health check's would have too.
        Assert.NotEmpty(await Capture.TraceAsync(otherTrace, Ct));
        await Task.Delay(250, Ct);
        Assert.DoesNotContain(Capture.Spans.Snapshot(), s => s.TraceId == healthTrace);
    }

    [Fact]
    public async Task The_claim_workflow_records_business_metrics()
    {
        var employee = await App.ClientForAsync(await App.CreateUserAsync());
        var approver = await App.ClientForAsync(await App.CreateUserAsync(UserRole.Approver));

        var approved = await SubmitAsync(employee, ExpenseCategory.Meals);
        var rejected = await SubmitAsync(employee);
        var withdrawn = await SubmitAsync(employee);
        await (await approver.PostAsJsonAsync($"/api/claims/{approved.Id}/approve", new { }, Ct)).ShouldHaveStatusAsync(HttpStatusCode.OK);
        await (await approver.PostAsJsonAsync($"/api/claims/{rejected.Id}/reject", new { reason = "No receipt" }, Ct)).ShouldHaveStatusAsync(HttpStatusCode.OK);
        await (await employee.PostAsync($"/api/claims/{withdrawn.Id}/withdraw", null, Ct)).ShouldHaveStatusAsync(HttpStatusCode.OK);
        await LoseAReviewRaceAsync(await SubmitAsync(employee), approver);

        App.Services.GetRequiredService<MeterProvider>().ForceFlush();

        // Other tests run in parallel and feed the same meter, so these are lower bounds.
        Assert.True(Sum("tally.claims.submitted", "tally.claim.category", "Meals") >= 1);
        Assert.True(Sum("tally.claims.decided", "tally.claim.outcome", "approved") >= 2);
        Assert.True(Sum("tally.claims.decided", "tally.claim.outcome", "rejected") >= 1);
        Assert.True(Sum("tally.claims.decided", "tally.claim.outcome", "withdrawn") >= 1);
        Assert.True(Sum("tally.claims.concurrent_updates", "tally.claim.operation", "claim.reject") >= 1);
        Assert.True(HistogramCount("tally.claims.review.duration", "tally.claim.outcome", "rejected") >= 1);
        Assert.Equal(0, HistogramCount("tally.claims.review.duration", "tally.claim.outcome", "withdrawn"));
        Assert.Contains(Capture.Metrics.Snapshot(), m => m.Name == "http.server.request.duration");
    }

    /// <summary>
    /// A second reviewer's unit of work reads the claim, the first approves it through the API,
    /// then the second rejects the stale copy, as in the concurrency test in ClaimWorkflowTests.
    /// </summary>
    private async Task LoseAReviewRaceAsync(ClaimResponse claim, HttpClient first)
    {
        await using var scope = App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TallyDbContext>();
        await db.Claims.SingleAsync(c => c.Id == claim.Id, Ct);

        await (await first.PostAsJsonAsync($"/api/claims/{claim.Id}/approve", new { }, Ct)).ShouldHaveStatusAsync(HttpStatusCode.OK);

        var second = await scope.ServiceProvider.GetRequiredService<ClaimService>().RejectAsync(
            new CurrentUser(Guid.NewGuid(), UserRole.Approver), claim.Id, "Too late", Ct);
        Assert.Equal("claim.concurrent_update", second.Error?.Code);
    }

    private IEnumerable<MetricPoint> Points(string metric, string tag, string value)
    {
        // Cumulative metrics: the newest snapshot holds the running totals.
        var snapshot = Capture.Metrics.Snapshot().LastOrDefault(m => m.Name == metric);
        Assert.True(snapshot is not null, $"No '{metric}' metric was exported.");
        foreach (var point in snapshot.MetricPoints)
        {
            foreach (var t in point.Tags)
            {
                if (t.Key == tag && Equals(t.Value, value))
                {
                    yield return point;
                }
            }
        }
    }

    private long Sum(string metric, string tag, string value) =>
        Points(metric, tag, value).Sum(p => p.GetSumLong());

    private long HistogramCount(string metric, string tag, string value) =>
        Points(metric, tag, value).Sum(p => p.GetHistogramCount());

    private async Task<ClaimResponse> SubmitAsync(HttpClient client, ExpenseCategory category = ExpenseCategory.Travel)
    {
        var response = await client.PostAsJsonAsync("/api/claims", new
        {
            description = "Taxi",
            category = category.ToString(),
            amount = 25m,
            currency = "USD",
            incurredOn = Today,
        }, Ct);
        return await response.ReadAsync<ClaimResponse>(HttpStatusCode.Created);
    }

    /// <summary>A request that carries a W3C traceparent, so the test can find its spans among everyone else's.</summary>
    private static HttpRequestMessage Traced(HttpMethod method, string url, ActivityTraceId traceId, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("traceparent", $"00-{traceId.ToHexString()}-{ActivitySpanId.CreateRandom().ToHexString()}-01");
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }
}
