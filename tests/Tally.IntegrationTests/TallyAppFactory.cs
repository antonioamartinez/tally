using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Tally.Domain;
using Tally.Web.Application;
using Tally.Web.Infrastructure.Data;

namespace Tally.IntegrationTests;

/// <summary>
/// Hosts the real app in memory against a real database. SQLite in-memory by default; set
/// TALLY_TEST_POSTGRES to a server connection string to run the same tests on Postgres.
/// Migrations run at startup, so every test run also proves the migrations apply cleanly.
/// </summary>
public sealed class TallyAppFactory : WebApplicationFactory<Program>
{
    public const string Password = "integration-test-password";

    private static readonly string? PostgresServer = Environment.GetEnvironmentVariable("TALLY_TEST_POSTGRES");

    private readonly string _connectionString;
    private readonly SqliteConnection? _keepAlive;
    private readonly string _receiptsPath = Path.Combine(Path.GetTempPath(), $"tally-receipts-{Guid.NewGuid():N}");

    public TallyAppFactory()
    {
        if (PostgresServer is not null)
        {
            _connectionString = $"{PostgresServer};Database=tally_test_{Guid.NewGuid():N}";
        }
        else
        {
            // A named shared-cache in-memory database lives as long as one connection is open.
            _connectionString = $"Data Source=file:tally-{Guid.NewGuid():N}?mode=memory&cache=shared";
            _keepAlive = new SqliteConnection(_connectionString);
            _keepAlive.Open();
        }
    }

    /// <summary>True when the tests run against Postgres rather than SQLite.</summary>
    public static bool UsesPostgres => PostgresServer is not null;

    public int LoginPermitsPerMinute { get; init; } = 10_000;

    public int RefreshPermitsPerMinute { get; init; } = 10_000;

    /// <summary>Addresses the app should believe forwarded headers from.</summary>
    public string[] KnownProxies { get; init; } = [];

    /// <summary>Address ranges (CIDR) the app should believe forwarded headers from.</summary>
    public string[] KnownNetworks { get; init; } = [];

    /// <summary>When set, spans and metrics are also kept in memory for tests to inspect.</summary>
    public TelemetryCapture? Telemetry { get; init; }

    /// <summary>Tests set this header to choose the connection's remote address.</summary>
    public const string RemoteIpHeader = "X-Test-Remote-Ip";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Tally", _connectionString);
        builder.UseSetting("Database:Provider", PostgresServer is null ? "Sqlite" : "Postgres");
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Database:SeedDemoData", "false");
        builder.UseSetting("Jwt:SigningKey", "integration-test-signing-key-0123456789abcdef");
        builder.UseSetting("Receipts:Store", "LocalDisk");
        builder.UseSetting("Receipts:LocalPath", _receiptsPath);
        builder.UseSetting("RateLimiting:LoginPermitsPerMinute", LoginPermitsPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("RateLimiting:RefreshPermitsPerMinute", RefreshPermitsPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture));
        for (var i = 0; i < KnownProxies.Length; i++)
        {
            builder.UseSetting($"ReverseProxy:KnownProxies:{i}", KnownProxies[i]);
        }

        for (var i = 0; i < KnownNetworks.Length; i++)
        {
            builder.UseSetting($"ReverseProxy:KnownNetworks:{i}", KnownNetworks[i]);
        }

        // The in-memory server has no real peer address; let a test pick one, before any of the
        // app's middleware runs.
        builder.ConfigureServices(s => s.AddSingleton<IStartupFilter, RemoteIpFromHeader>());

        if (Telemetry is { } telemetry)
        {
            builder.ConfigureServices(s => s
                .ConfigureOpenTelemetryTracerProvider(t => t.AddInMemoryExporter(telemetry.Spans))
                .ConfigureOpenTelemetryMeterProvider(m => m.AddInMemoryExporter(telemetry.Metrics)));
        }
    }

    /// <summary>Creates a user directly in the database. Approvers can't self-register, by design.</summary>
    public async Task<TestUser> CreateUserAsync(UserRole role = UserRole.Employee)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TallyDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();

        var name = $"{role} {Guid.NewGuid():N}"[..20];
        var user = User.Create($"{Guid.NewGuid():N}@example.test", name, role);
        user.SetPasswordHash(hasher.HashPassword(user, Password));
        db.Users.Add(user);
        await db.SaveChangesAsync();

        return new TestUser(user.Id, user.Email, name, role);
    }

    /// <summary>An HttpClient that sends a bearer token for the given user.</summary>
    public async Task<HttpClient> ClientForAsync(TestUser user)
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/token", new { user.Email, Password });
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(Json.Options);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return client;
    }

    public async Task<T> WithDbAsync<T>(Func<TallyDbContext, Task<T>> work)
    {
        await using var scope = Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<TallyDbContext>());
    }

    public override async ValueTask DisposeAsync()
    {
        if (PostgresServer is not null)
        {
            await WithDbAsync(db => db.Database.EnsureDeletedAsync());
        }

        await base.DisposeAsync();
        if (_keepAlive is not null)
        {
            await _keepAlive.DisposeAsync();
        }

        if (Directory.Exists(_receiptsPath))
        {
            Directory.Delete(_receiptsPath, recursive: true);
        }
    }
}

public sealed record TestUser(Guid Id, string Email, string DisplayName, UserRole Role);

internal sealed class RemoteIpFromHeader : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            if (context.Request.Headers.TryGetValue(TallyAppFactory.RemoteIpHeader, out var value))
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(value.ToString());
            }

            return nextMiddleware(context);
        });
        next(app);
    };
}
