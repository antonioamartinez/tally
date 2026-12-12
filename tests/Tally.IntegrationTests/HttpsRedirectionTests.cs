using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Tally.IntegrationTests;

public sealed class HttpsRedirectionTests
{
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Plain_http_is_served_by_default_because_tls_ends_at_the_load_balancer()
    {
        await using var app = new TallyAppFactory();

        using var response = await NoRedirects(app).GetAsync("/Account/Login", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task When_switched_on_plain_http_is_redirected_to_https()
    {
        await using var app = new TallyAppFactory();
        using var redirecting = Redirecting(app);

        using var response = await NoRedirects(redirecting).GetAsync("/Account/Login?returnUrl=%2FClaims", Ct);

        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Equal("https://localhost/Account/Login?returnUrl=%2FClaims", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task When_switched_on_a_request_a_trusted_proxy_says_was_https_is_not_redirected()
    {
        await using var app = new TallyAppFactory { KnownProxies = ["10.0.0.5"] };
        using var redirecting = Redirecting(app);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/Account/Login");
        request.Headers.Add(TallyAppFactory.RemoteIpHeader, "10.0.0.5");
        request.Headers.Add("X-Forwarded-Proto", "https");

        using var response = await NoRedirects(redirecting).SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task When_switched_on_health_checks_still_answer_over_plain_http()
    {
        await using var app = new TallyAppFactory();
        using var redirecting = Redirecting(app);

        using var response = await NoRedirects(redirecting).GetAsync("/health", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static WebApplicationFactory<Program> Redirecting(TallyAppFactory app) =>
        app.WithWebHostBuilder(b => b
            .UseSetting("HttpsRedirection:Enabled", "true")
            .UseSetting("HttpsRedirection:HttpsPort", "443"));

    private static HttpClient NoRedirects(WebApplicationFactory<Program> app) =>
        app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
}
