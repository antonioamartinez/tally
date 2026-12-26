using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Tally.IntegrationTests;

/// <summary>
/// Walks every endpoint the app maps and sends it an anonymous request, so a new endpoint that
/// forgets its authorization fails here instead of shipping open.
/// </summary>
public sealed class EndpointAuthorizationTests(TallyAppFactory app) : IClassFixture<TallyAppFactory>
{
    /// <summary>Route patterns that are meant to answer without a signed-in user.</summary>
    private static readonly HashSet<string> Public =
    [
        "/api/auth/register",
        "/api/auth/token",
        "/api/auth/refresh",
        "/api/auth/sign-out",
        "/health",
        "/openapi/{documentName}.json",
        "/",
        "/Index",
        "/Account/Login",
        "/Account/Logout",
        "/Account/AccessDenied",
    ];

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_endpoint_outside_the_public_list_rejects_anonymous_requests()
    {
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var endpoints = Endpoints();
        var open = new List<string>();

        foreach (var (pattern, method) in endpoints.Where(e => !Public.Contains(e.Pattern)))
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), Concrete(pattern));
            using var response = await client.SendAsync(request, Ct);

            var rejected = pattern.StartsWith("/api/", StringComparison.Ordinal)
                ? response.StatusCode == HttpStatusCode.Unauthorized
                : response.StatusCode == HttpStatusCode.Redirect
                    && response.Headers.Location is { } location
                    && new Uri(client.BaseAddress!, location).AbsolutePath == "/Account/Login";
            if (!rejected)
            {
                open.Add($"{method} {pattern} answered {(int)response.StatusCode}");
            }
        }

        Assert.Empty(open);
        Assert.Contains(endpoints, e => e.Pattern == "/api/claims/{id:guid}/approve");
        Assert.Contains(endpoints, e => e.Pattern == "/Claims");
    }

    [Fact]
    public void Every_entry_on_the_public_list_is_still_mapped()
    {
        var patterns = Endpoints().Select(e => e.Pattern).ToHashSet();

        Assert.Subset(patterns, Public);
    }

    private List<(string Pattern, string Method)> Endpoints() =>
        app.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is not null)
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(m => ("/" + e.RoutePattern.RawText!.TrimStart('/'), m)))
            .Distinct()
            .ToList();

    /// <summary>Fills route parameters with values that satisfy their constraints.</summary>
    private static string Concrete(string pattern) =>
        Regex.Replace(pattern, "{([^}]*)}", m => m.Groups[1].Value.Contains(":guid", StringComparison.Ordinal)
            ? Guid.NewGuid().ToString()
            : "EUR");
}
