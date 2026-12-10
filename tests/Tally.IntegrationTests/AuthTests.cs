using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Tally.Domain;
using Tally.Web.Application;

namespace Tally.IntegrationTests;

public sealed class AuthTests(TallyAppFactory app) : IClassFixture<TallyAppFactory>
{
    [Fact]
    public async Task Api_requires_a_bearer_token()
    {
        var response = await app.CreateClient().GetAsync("/api/claims", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Register_then_sign_in_returns_a_working_token()
    {
        var client = app.CreateClient();
        var email = $"{Guid.NewGuid():N}@example.test";
        var ct = TestContext.Current.CancellationToken;

        var registered = await client.PostAsJsonAsync(
            "/api/auth/register", new { email, displayName = "New Person", password = "a-long-enough-password" }, ct);
        await registered.ReadAsync<RegisterResponse>(HttpStatusCode.OK);

        var tokenResponse = await client.PostAsJsonAsync("/api/auth/token", new { email, password = "a-long-enough-password" }, ct);
        var token = await tokenResponse.ReadAsync<TokenResponse>(HttpStatusCode.OK);

        client.DefaultRequestHeaders.Authorization = new("Bearer", token.AccessToken);
        var me = await (await client.GetAsync("/api/auth/me", ct)).ReadAsync<UserResponse>(HttpStatusCode.OK);
        Assert.Equal(email, me.Email);
        Assert.Equal(UserRole.Employee, me.Role);
    }

    [Fact]
    public async Task Registering_a_taken_email_looks_the_same_and_changes_nothing()
    {
        var client = app.CreateClient();
        var body = new { email = $"{Guid.NewGuid():N}@example.test", displayName = "Twice", password = "a-long-enough-password" };
        var ct = TestContext.Current.CancellationToken;

        var first = await client.PostAsJsonAsync("/api/auth/register", body, ct);
        var second = await client.PostAsJsonAsync(
            "/api/auth/register", body with { email = body.email.ToUpperInvariant(), password = "a-different-long-password" }, ct);

        // Nothing in the response tells a caller the email was already registered.
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(ct), await second.Content.ReadAsStringAsync(ct));

        // And the second attempt did not take over the account.
        var hijack = await client.PostAsJsonAsync("/api/auth/token", new { body.email, password = "a-different-long-password" }, ct);
        await hijack.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.invalid_credentials");
        await (await client.PostAsJsonAsync("/api/auth/token", new { body.email, body.password }, ct)).ShouldHaveStatusAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Registration_is_rate_limited()
    {
        await using var limited = new TallyAppFactory { LoginPermitsPerMinute = 2 };
        var client = limited.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            var body = new { email = $"{Guid.NewGuid():N}@example.test", displayName = "Probe", password = "a-long-enough-password" };
            statuses.Add((await client.PostAsJsonAsync("/api/auth/register", body, ct)).StatusCode);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
    }

    [Fact]
    public async Task Behind_a_known_proxy_each_client_gets_its_own_limit_and_others_cannot_spoof_one()
    {
        await using var limited = new TallyAppFactory { LoginPermitsPerMinute = 1, KnownProxies = ["10.0.0.5"] };
        var ct = TestContext.Current.CancellationToken;

        async Task<HttpStatusCode> SignIn(string remote, string forwardedFor)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/token")
            {
                Content = JsonContent.Create(new { email = "nobody@example.test", password = "whatever" }),
            };
            request.Headers.Add(TallyAppFactory.RemoteIpHeader, remote);
            request.Headers.Add("X-Forwarded-For", forwardedFor);
            return (await limited.CreateClient().SendAsync(request, ct)).StatusCode;
        }

        // Through the proxy: one client using up its limit does not lock out another.
        Assert.Equal(HttpStatusCode.Unauthorized, await SignIn("10.0.0.5", "203.0.113.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await SignIn("10.0.0.5", "203.0.113.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignIn("10.0.0.5", "203.0.113.2"));

        // A direct caller can't escape its limit by inventing X-Forwarded-For values.
        Assert.Equal(HttpStatusCode.Unauthorized, await SignIn("198.51.100.7", "203.0.113.50"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await SignIn("198.51.100.7", "203.0.113.51"));
    }

    [Theory]
    [InlineData("10.0.0.7", true)]
    [InlineData("198.51.100.7", false)]
    public async Task Https_claimed_by_a_proxy_marks_the_cookie_Secure_and_sends_HSTS_only_if_the_proxy_is_trusted(string remote, bool secure)
    {
        await using var proxied = new TallyAppFactory { KnownNetworks = ["10.0.0.0/24"] };
        var user = await proxied.CreateUserAsync();
        using var client = proxied.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var ct = TestContext.Current.CancellationToken;

        using var page = await client.GetAsync("/Account/Login", ct);
        var html = await page.Content.ReadAsStringAsync(ct);
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success, "The login page should carry an antiforgery token.");
        var antiforgery = token.Groups[1].Value;
        var antiforgeryCookie = page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal)).Split(';')[0];

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Account/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Input.Email"] = user.Email,
                ["Input.Password"] = TallyAppFactory.Password,
                ["__RequestVerificationToken"] = antiforgery,
            }),
        };
        // HSTS is never sent for localhost, so use a real-looking host.
        request.Headers.Host = "tally.example";
        request.Headers.Add("Cookie", antiforgeryCookie);
        request.Headers.Add(TallyAppFactory.RemoteIpHeader, remote);
        request.Headers.Add("X-Forwarded-For", "203.0.113.1");
        request.Headers.Add("X-Forwarded-Proto", "https");
        using var response = await client.SendAsync(request, ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(secure, response.Headers.Contains("Strict-Transport-Security"));
        var authCookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("tally.auth=", StringComparison.Ordinal));
        Assert.Equal(secure, authCookie.Split(';').Any(part => part.Trim().Equals("secure", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Short_passwords_fail_validation()
    {
        var response = await app.CreateClient().PostAsJsonAsync(
            "/api/auth/register",
            new { email = "short@example.test", displayName = "Short", password = "short" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Password", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Wrong_password_is_unauthorized()
    {
        var user = await app.CreateUserAsync();

        var response = await app.CreateClient().PostAsJsonAsync(
            "/api/auth/token", new { user.Email, password = "not-the-password" }, TestContext.Current.CancellationToken);

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.invalid_credentials");
    }

    [Fact]
    public async Task Token_endpoint_is_rate_limited()
    {
        await using var limited = new TallyAppFactory { LoginPermitsPerMinute = 2 };
        var client = limited.CreateClient();
        var body = new { email = "nobody@example.test", password = "whatever" };
        var ct = TestContext.Current.CancellationToken;

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            statuses.Add((await client.PostAsJsonAsync("/api/auth/token", body, ct)).StatusCode);
        }

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests], statuses);
    }
}
