using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tally.Web.Application;
using Tally.Web.Infrastructure.Storage;

namespace Tally.IntegrationTests;

public sealed class PlatformTests(TallyAppFactory app) : IClassFixture<TallyAppFactory>
{
    [Fact]
    public async Task Health_check_reports_healthy()
    {
        var response = await app.CreateClient().GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OpenApi_document_describes_the_bearer_scheme()
    {
        var json = await app.CreateClient().GetStringAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        Assert.Contains("\"bearer\"", json);
        Assert.Contains("/api/claims/{id}/approve", json);
    }

    [Fact]
    public async Task Pages_redirect_anonymous_users_to_sign_in()
    {
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var response = await client.GetAsync("/Claims", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Account/Login", response.Headers.Location?.PathAndQuery);
    }

    [Fact]
    public async Task Malformed_json_is_a_bad_request_not_a_server_error()
    {
        var client = app.CreateClient();
        using var content = new StringContent("{\"email\": ", System.Text.Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/api/auth/token", content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_api_route_answers_with_problem_details()
    {
        var response = await app.CreateClient().GetAsync("/api/no-such-thing", TestContext.Current.CancellationToken);

        await ShouldBeBareProblemAsync(response, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_wrong_method_on_an_api_route_answers_with_problem_details()
    {
        var response = await app.CreateClient().GetAsync($"/api/claims/{Guid.NewGuid()}/approve", TestContext.Current.CancellationToken);

        await ShouldBeBareProblemAsync(response, HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task A_missing_token_answers_with_problem_details()
    {
        var response = await app.CreateClient().GetAsync("/api/claims", TestContext.Current.CancellationToken);

        await ShouldBeBareProblemAsync(response, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_rate_limited_api_request_answers_with_problem_details()
    {
        await using var limited = new TallyAppFactory { LoginPermitsPerMinute = 1 };
        var client = limited.CreateClient();
        var ct = TestContext.Current.CancellationToken;
        var body = new { email = "nobody@example.test", password = "whatever" };

        await (await client.PostAsJsonAsync("/api/auth/token", body, ct)).ShouldHaveStatusAsync(HttpStatusCode.Unauthorized);
        var response = await client.PostAsJsonAsync("/api/auth/token", body, ct);

        await ShouldBeBareProblemAsync(response, HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task An_unhandled_exception_is_a_500_problem_that_does_not_leak_the_exception()
    {
        var ct = TestContext.Current.CancellationToken;
        using var broken = app.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IReceiptStore, BrokenStore>()));
        var user = await app.CreateUserAsync();
        var client = broken.CreateClient();
        var token = await (await client.PostAsJsonAsync("/api/auth/token", new { user.Email, Password = TallyAppFactory.Password }, ct))
            .ReadAsync<TokenResponse>(HttpStatusCode.OK);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        var claim = await (await client.PostAsJsonAsync("/api/claims", new
        {
            description = "Taxi",
            category = "Travel",
            amount = 25m,
            currency = "USD",
            incurredOn = DateOnly.FromDateTime(DateTime.UtcNow),
        }, ct)).ReadAsync<ClaimResponse>(HttpStatusCode.Created);

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent("%PDF-1.7\nfake receipt body\n%%EOF"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", "receipt.pdf");
        var response = await client.PostAsync($"/api/claims/{claim.Id}/receipt", form, ct);

        await ShouldBeBareProblemAsync(response, HttpStatusCode.InternalServerError);
        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain(BrokenStore.Message, body);
        Assert.DoesNotContain(nameof(InvalidOperationException), body);
    }

    /// <summary>A problem response the framework wrote: right status, problem+json, a trace id to search for.</summary>
    private static async Task ShouldBeBareProblemAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        await response.ShouldHaveStatusAsync(expected);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal((int)expected, doc.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(doc.RootElement.GetProperty("traceId").GetString()));
    }

    private sealed class BrokenStore : IReceiptStore
    {
        public const string Message = "Simulated storage outage with internal detail.";

        public Task SaveAsync(string key, Stream content, string contentType, CancellationToken ct) =>
            throw new InvalidOperationException(Message);

        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct) => Task.FromResult<Stream?>(null);

        public Task DeleteAsync(string key, CancellationToken ct) => Task.CompletedTask;
    }
}
