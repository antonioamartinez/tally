using System.Diagnostics;
using System.Net;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Scalar.AspNetCore;
using Tally.Domain;
using Tally.Web.Api;
using Tally.Web.Application;
using Tally.Web.Infrastructure.Auth;
using Tally.Web.Infrastructure.Data;
using Tally.Web.Infrastructure.Storage;
using Tally.Web.Infrastructure.Telemetry;

var builder = WebApplication.CreateBuilder(args);

if (!builder.Environment.IsDevelopment())
{
    // One JSON object per line, ready for a log shipper.
    builder.Logging.ClearProviders().AddJsonConsole();
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddTallyData(builder.Configuration);
builder.Services.AddTallyAuth(builder.Configuration);
builder.Services.AddTallyTelemetry(builder.Configuration);
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<TokenService>();
builder.Services.AddHostedService<RefreshTokenCleanup>();
builder.Services.AddScoped<ClaimService>();
builder.Services.AddScoped<ExchangeRateService>();
builder.Services.AddOptions<ReportingOptions>()
    .Bind(builder.Configuration.GetSection(ReportingOptions.Section))
    .Validate(o => Money.SupportedCurrencies.Contains(o.BaseCurrency), "Reporting:BaseCurrency must be a supported currency.")
    .ValidateOnStart();
builder.Services.AddScoped<ReceiptService>();
builder.Services.AddTallyReceiptStorage(builder.Configuration, builder.Environment);
builder.Services.AddScoped<AuditService>();

builder.Services.AddValidation();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
    ctx.ProblemDetails.Extensions.TryAdd("traceId", Activity.Current?.Id ?? ctx.HttpContext.TraceIdentifier));
builder.Services.AddOpenApi(o => o.AddDocumentTransformer<BearerSecuritySchemeTransformer>());

// Behind a reverse proxy every request arrives from the proxy's address over plain HTTP, so the
// app reads the client address from X-Forwarded-For (for per-client limits) and the original
// scheme from X-Forwarded-Proto (so the sign-in cookie is marked Secure and HSTS is sent when
// the browser used HTTPS). With the default ForwardLimit of 1 only the last entry of each header
// is read. Only listed proxies, or proxies inside listed address ranges, are
// believed; anyone else sending these headers is ignored, so a direct caller can't pick its own
// rate-limit bucket or claim HTTPS, as long as the listed addresses cover only the proxy.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var proxy in builder.Configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [])
    {
        o.KnownProxies.Add(IPAddress.Parse(proxy));
    }

    foreach (var network in builder.Configuration.GetSection("ReverseProxy:KnownNetworks").Get<string[]>() ?? [])
    {
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }
});

// TLS normally ends at the load balancer or reverse proxy, which redirects plain HTTP itself, so
// the app doesn't by default. Turn this on when nothing in front of the app does that.
var httpsRedirect = builder.Configuration.GetValue("HttpsRedirection:Enabled", false);
if (httpsRedirect)
{
    builder.Services.AddHttpsRedirection(o => o.HttpsPort = builder.Configuration.GetValue<int?>("HttpsRedirection:HttpsPort"));
}

var loginPermitsPerMinute = builder.Configuration.GetValue("RateLimiting:LoginPermitsPerMinute", 10);
var refreshPermitsPerMinute = builder.Configuration.GetValue("RateLimiting:RefreshPermitsPerMinute", 120);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(AuthEndpoints.AuthRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = loginPermitsPerMinute, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(AuthEndpoints.RefreshRateLimit, http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = refreshPermitsPerMinute, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/Claims");
    o.Conventions.AuthorizeFolder("/Reviews", Policies.Approver);
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    // Malformed JSON is the caller's fault: 400, not 500.
    StatusCodeSelector = ex => ex is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError,
});
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

if (httpsRedirect)
{
    // An API client that sent a password or bearer token over plain HTTP has already leaked it,
    // and a redirect would only have it send the secret again. Refuse instead, so it gets fixed.
    app.MapWhen(
        http => http.Request.Path.StartsWithSegments("/api") && !http.Request.IsHttps,
        branch => branch.Run(http => TypedResults.Problem(
            title: "The API only accepts HTTPS. Send this request to the https:// address.",
            statusCode: StatusCodes.Status400BadRequest,
            extensions: new Dictionary<string, object?> { ["code"] = "api.https_required" }).ExecuteAsync(http)));

    // Health probes usually come over plain HTTP from inside the network; answer them directly.
    app.UseWhen(
        http => !http.Request.Path.StartsWithSegments("/health") && !http.Request.Path.StartsWithSegments("/api"),
        branch => branch.UseHttpsRedirection());
}

// Responses the framework sends with no body (an unknown API route, the wrong method, a missing
// token, a rate limit) get a problem details body too, so API clients see one error shape.
app.UseWhen(http => http.Request.Path.StartsWithSegments("/api"), branch => branch.UseStatusCodePages());

app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

var api = app.MapGroup("/api").RequireAuthorization(Policies.ApiUser);
api.MapAuthEndpoints();
api.MapClaimEndpoints();
api.MapExchangeRateEndpoints();
api.MapReceiptEndpoints();
api.MapAuditEndpoints();

app.MapOpenApi();
if (app.Configuration.GetValue("ApiDocs:Enabled", app.Environment.IsDevelopment()))
{
    app.MapScalarApiReference();
}

app.MapHealthChecks("/health");
app.MapRazorPages();

app.Run();

/// <summary>Entry point, exposed so integration tests can host the app in memory.</summary>
public partial class Program;
