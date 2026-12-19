using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Tally.Web.Application;
using Tally.Web.Infrastructure.Auth;
using Tally.Web.Infrastructure.Data;

namespace Tally.IntegrationTests;

public sealed class RefreshTokenTests(TallyAppFactory app) : IClassFixture<TallyAppFactory>
{
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sign_in_returns_a_short_lived_access_token_and_a_refresh_token_stored_only_as_a_hash()
    {
        var user = await app.CreateUserAsync();

        var tokens = await SignIn(app.CreateClient(), user);

        Assert.InRange(tokens.ExpiresAtUtc - DateTime.UtcNow, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15.1));
        Assert.InRange(tokens.RefreshTokenExpiresAtUtc - DateTime.UtcNow, TimeSpan.FromDays(6.9), TimeSpan.FromDays(7.1));
        Assert.False(string.IsNullOrWhiteSpace(tokens.RefreshToken));
        var stored = await app.WithDbAsync(db => db.RefreshTokens.Where(t => t.UserId == user.Id).Select(t => t.TokenHash).ToListAsync(Ct));
        Assert.DoesNotContain(tokens.RefreshToken, stored);
    }

    [Fact]
    public async Task A_refresh_token_buys_a_new_working_pair()
    {
        var user = await app.CreateUserAsync();
        var client = app.CreateClient();
        var first = await SignIn(client, user);

        var second = await (await Refresh(client, first.RefreshToken)).ReadAsync<TokenResponse>(HttpStatusCode.OK);

        Assert.NotEqual(first.RefreshToken, second.RefreshToken);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", second.AccessToken);
        var me = await (await client.GetAsync("/api/auth/me", Ct)).ReadAsync<UserResponse>(HttpStatusCode.OK);
        Assert.Equal(user.Id, me.Id);

        // The new refresh token rotates too.
        await (await Refresh(client, second.RefreshToken)).ShouldHaveStatusAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Reusing_a_refresh_token_revokes_every_token_from_that_sign_in_but_no_other()
    {
        var user = await app.CreateUserAsync();
        var client = app.CreateClient();
        var stolen = await SignIn(client, user);
        var otherDevice = await SignIn(client, user);
        var rotated = await (await Refresh(client, stolen.RefreshToken)).ReadAsync<TokenResponse>(HttpStatusCode.OK);

        // Someone replays the token that was already exchanged.
        await (await Refresh(client, stolen.RefreshToken)).ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.refresh_token_reused");

        // The legitimate holder's newer token from the same sign-in no longer works either.
        await (await Refresh(client, rotated.RefreshToken)).ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.invalid_refresh_token");

        // A separate sign-in is untouched.
        await (await Refresh(client, otherDevice.RefreshToken)).ShouldHaveStatusAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_unknown_refresh_token_is_unauthorized()
    {
        var response = await Refresh(app.CreateClient(), "not-a-token-the-server-issued");

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.invalid_refresh_token");
    }

    [Fact]
    public async Task An_expired_refresh_token_is_unauthorized()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var database = new TallyAppFactory();
        using var timed = database.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<TimeProvider>(clock)));
        var user = await database.CreateUserAsync();
        var client = timed.CreateClient();
        var tokens = await SignIn(client, user);

        clock.Advance(TimeSpan.FromDays(7) + TimeSpan.FromSeconds(1));

        await (await Refresh(client, tokens.RefreshToken)).ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.invalid_refresh_token");
    }

    [Fact]
    public async Task Refresh_has_its_own_rate_limit_and_still_works_after_sign_in_is_limited()
    {
        await using var limited = new TallyAppFactory { LoginPermitsPerMinute = 1, RefreshPermitsPerMinute = 2 };
        var user = await limited.CreateUserAsync();
        var client = limited.CreateClient();
        var tokens = await SignIn(client, user);

        // The single sign-in used up the login budget.
        var again = await client.PostAsJsonAsync("/api/auth/token", new { user.Email, Password = TallyAppFactory.Password }, Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, again.StatusCode);

        // Refresh has a budget of its own.
        var refreshed = await (await Refresh(client, tokens.RefreshToken)).ReadAsync<TokenResponse>(HttpStatusCode.OK);
        await (await Refresh(client, refreshed.RefreshToken)).ShouldHaveStatusAsync(HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Refresh(client, refreshed.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task Signing_out_revokes_every_token_from_that_sign_in_but_no_other()
    {
        var user = await app.CreateUserAsync();
        var client = app.CreateClient();
        var first = await SignIn(client, user);
        var otherDevice = await SignIn(client, user);
        var current = await (await Refresh(client, first.RefreshToken)).ReadAsync<TokenResponse>(HttpStatusCode.OK);

        await (await SignOut(client, current.RefreshToken)).ShouldHaveStatusAsync(HttpStatusCode.NoContent);

        await (await Refresh(client, current.RefreshToken)).ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.invalid_refresh_token");

        // The used token from the same sign-in is revoked too, so it reads as invalid, not reused.
        await (await Refresh(client, first.RefreshToken)).ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.invalid_refresh_token");
        await (await Refresh(client, otherDevice.RefreshToken)).ShouldHaveStatusAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Signing_out_with_an_older_token_from_the_same_sign_in_revokes_the_current_one()
    {
        var user = await app.CreateUserAsync();
        var client = app.CreateClient();
        var first = await SignIn(client, user);
        var current = await (await Refresh(client, first.RefreshToken)).ReadAsync<TokenResponse>(HttpStatusCode.OK);

        await (await SignOut(client, first.RefreshToken)).ShouldHaveStatusAsync(HttpStatusCode.NoContent);

        await (await Refresh(client, current.RefreshToken)).ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.invalid_refresh_token");
    }

    [Theory]
    [InlineData(RaceAction.Revoke)]
    [InlineData(RaceAction.Delete)]
    public async Task A_token_revoked_or_deleted_while_being_refreshed_is_invalid_not_reused(RaceAction action)
    {
        var race = new ChangeTokenBeforeUse(action);
        using var racing = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.ConfigureDbContext<SqliteTallyDbContext>(o => o.AddInterceptors(race));
            s.ConfigureDbContext<PostgresTallyDbContext>(o => o.AddInterceptors(race));
        }));
        var user = await app.CreateUserAsync();
        var client = racing.CreateClient();
        var first = await SignIn(client, user);
        var current = await (await Refresh(client, first.RefreshToken)).ReadAsync<TokenResponse>(HttpStatusCode.OK);

        // A sign-out (revoke) or cleanup (delete) lands between the refresh reading the token and
        // using it up.
        race.Arm(current.RefreshToken);
        await (await Refresh(client, current.RefreshToken)).ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.invalid_refresh_token");

        // Not treated as reuse, so the rest of the sign-in wasn't revoked by the refresh.
        Assert.True(race.Fired);
        var used = Assert.Single(await RowsFor(racing, user), t => t.UsedAtUtc is not null);
        Assert.Null(used.RevokedAtUtc);
    }

    [Fact]
    public async Task Signing_out_with_an_unknown_token_answers_the_same_as_a_known_one()
    {
        var response = await SignOut(app.CreateClient(), "not-a-token-the-server-issued");

        await response.ShouldHaveStatusAsync(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Signing_out_while_a_refresh_is_in_flight_also_revokes_the_token_that_refresh_issues()
    {
        // SQLite runs one writer at a time, so this race only exists on Postgres.
        Assert.SkipUnless(TallyAppFactory.UsesPostgres, "Needs Postgres, where read committed lets the race happen.");

        var pause = new PauseTokenInsert();
        using var racing = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.ConfigureDbContext<PostgresTallyDbContext>(o => o.AddInterceptors(pause))));
        var user = await app.CreateUserAsync();
        var client = racing.CreateClient();
        var tokens = await SignIn(client, user);

        // The refresh has used up its token, so it holds that row's lock, and stops just before
        // inserting the next token.
        pause.Arm();
        var refresh = Refresh(client, tokens.RefreshToken);
        await pause.Reached.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        // The sign-out's first revoke waits on that lock. Let the refresh go only once it does.
        var signOut = SignOut(client, tokens.RefreshToken);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await app.WithDbAsync(CountLockWaitsAsync) == 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The sign-out never waited on the refresh's lock.");
            await Task.Delay(20, Ct);
        }

        pause.Release();
        var issued = await (await refresh).ReadAsync<TokenResponse>(HttpStatusCode.OK);
        await (await signOut).ShouldHaveStatusAsync(HttpStatusCode.NoContent);

        await (await Refresh(client, issued.RefreshToken)).ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.invalid_refresh_token");
    }

    private static Task<int> CountLockWaitsAsync(TallyDbContext db) =>
        db.Database.SqlQueryRaw<int>(
            "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'")
            .SingleAsync();

    [Fact]
    public async Task Cleanup_deletes_expired_and_revoked_tokens_and_keeps_used_ones_that_can_still_catch_reuse()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var database = new TallyAppFactory();
        using var timed = database.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<TimeProvider>(clock)));
        var user = await database.CreateUserAsync();
        var client = timed.CreateClient();

        // This sign-in will have expired by the time cleanup runs.
        await SignIn(client, user);
        clock.Advance(TimeSpan.FromDays(4));

        // This one has a used token and a live one.
        var kept = await SignIn(client, user);
        var live = await (await Refresh(client, kept.RefreshToken)).ReadAsync<TokenResponse>(HttpStatusCode.OK);

        // This one is signed out, so its token is revoked.
        var signedOut = await SignIn(client, user);
        await (await SignOut(client, signedOut.RefreshToken)).ShouldHaveStatusAsync(HttpStatusCode.NoContent);

        clock.Advance(TimeSpan.FromDays(3) + TimeSpan.FromSeconds(1));
        await using (var scope = timed.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TokenService>().DeleteStaleAsync(Ct);
        }

        var left = await RowsFor(timed, user);
        Assert.Equal(2, left.Count);
        Assert.All(left, t => Assert.Null(t.RevokedAtUtc));
        Assert.Single(left, t => t.UsedAtUtc is not null);

        // The used token that was kept still gives a copy away.
        await (await Refresh(client, kept.RefreshToken)).ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.refresh_token_reused");
        await (await Refresh(client, live.RefreshToken)).ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "auth.invalid_refresh_token");
    }

    [Fact]
    public async Task Cleanup_runs_by_itself_every_interval()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var database = new TallyAppFactory();
        using var timed = database.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<TimeProvider>(clock)));
        var user = await database.CreateUserAsync();
        var client = timed.CreateClient();
        var tokens = await SignIn(client, user);
        await (await SignOut(client, tokens.RefreshToken)).ShouldHaveStatusAsync(HttpStatusCode.NoContent);

        // The service starts its timer on a background task, so keep moving the clock in case the
        // first advance came before the timer existed.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while ((await RowsFor(timed, user)).Count > 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "The revoked token was not cleaned up.");
            clock.Advance(RefreshTokenCleanup.Interval);
            await Task.Delay(50, Ct);
        }
    }

    public enum RaceAction
    {
        Revoke,
        Delete,
    }

    /// <summary>
    /// Once armed, revokes or deletes the token's row on the same connection and transaction just
    /// before the refresh's conditional update that would use it up.
    /// </summary>
    private sealed class ChangeTokenBeforeUse(RaceAction action) : DbCommandInterceptor
    {
        private string? _hash;

        public bool Fired { get; private set; }

        public void Arm(string refreshToken) =>
            _hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken)));

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var hash = _hash;
            if (hash is not null && command.CommandText.Contains("\"UsedAtUtc\" =", StringComparison.Ordinal))
            {
                _hash = null;
                await using var change = command.Connection!.CreateCommand();
                change.Transaction = command.Transaction;
                change.CommandText = action == RaceAction.Revoke
                    ? "UPDATE \"RefreshTokens\" SET \"RevokedAtUtc\" = \"CreatedAtUtc\" WHERE \"TokenHash\" = @hash"
                    : "DELETE FROM \"RefreshTokens\" WHERE \"TokenHash\" = @hash";
                var parameter = change.CreateParameter();
                parameter.ParameterName = "@hash";
                parameter.Value = hash;
                change.Parameters.Add(parameter);
                Assert.Equal(1, await change.ExecuteNonQueryAsync(cancellationToken));
                Fired = true;
            }

            return result;
        }
    }

    /// <summary>Once armed, holds the next refresh token insert until released.</summary>
    private sealed class PauseTokenInsert : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;

        public Task Reached => _reached.Task;

        public void Arm() => Interlocked.Exchange(ref _armed, 1);

        public void Release() => _release.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await PauseIfTokenInsertAsync(command);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await PauseIfTokenInsertAsync(command);
            return result;
        }

        private async Task PauseIfTokenInsertAsync(DbCommand command)
        {
            if (command.CommandText.Contains("INSERT INTO \"RefreshTokens\"", StringComparison.Ordinal)
                && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                _reached.TrySetResult();
                await _release.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
        }
    }

    private async Task<List<RefreshToken>> RowsFor(WebApplicationFactory<Program> factory, TestUser user)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TallyDbContext>();
        return await db.RefreshTokens.AsNoTracking().Where(t => t.UserId == user.Id).ToListAsync(Ct);
    }

    private async Task<TokenResponse> SignIn(HttpClient client, TestUser user)
    {
        var response = await client.PostAsJsonAsync("/api/auth/token", new { user.Email, Password = TallyAppFactory.Password }, Ct);
        return await response.ReadAsync<TokenResponse>(HttpStatusCode.OK);
    }

    private Task<HttpResponseMessage> Refresh(HttpClient client, string refreshToken) =>
        client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken }, Ct);

    private Task<HttpResponseMessage> SignOut(HttpClient client, string refreshToken) =>
        client.PostAsJsonAsync("/api/auth/sign-out", new { refreshToken }, Ct);
}
