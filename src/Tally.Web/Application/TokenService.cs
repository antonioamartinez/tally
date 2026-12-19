using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Tally.Domain;
using Tally.Web.Infrastructure.Auth;
using Tally.Web.Infrastructure.Data;

namespace Tally.Web.Application;

/// <summary>
/// Issues a short-lived access token with a refresh token, and exchanges a refresh token for
/// the next pair. Refresh tokens rotate: each works once. Presenting one a second time means
/// someone else has a copy, so every token from the same sign-in is revoked.
/// </summary>
public sealed partial class TokenService(
    TallyDbContext db,
    TokenIssuer issuer,
    IOptions<JwtOptions> options,
    TimeProvider clock,
    ILogger<TokenService> logger)
{
    private static readonly Error InvalidRefreshToken = Error.Unauthorized(
        "auth.invalid_refresh_token", "The refresh token is not valid or has expired. Sign in again.");

    private static readonly Error ReusedRefreshToken = Error.Unauthorized(
        "auth.refresh_token_reused",
        "This refresh token was already used, so every token from the same sign-in has been revoked. Sign in again.");

    /// <summary>Starts a new token family at sign-in.</summary>
    public async Task<TokenResponse> IssueAsync(User user, CancellationToken ct)
    {
        var response = AddPair(user, Guid.CreateVersion7(), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        return response;
    }

    public async Task<Result<TokenResponse>> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        var hash = Hash(refreshToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await db.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is null || stored.RevokedAtUtc is not null || stored.ExpiresAtUtc <= now)
        {
            return InvalidRefreshToken;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Use the token up in one statement, so two requests racing with the same token can't
        // both get through: the second updates nothing and is treated as reuse.
        var usedNow = await db.RefreshTokens
            .Where(t => t.Id == stored.Id && t.UsedAtUtc == null && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAtUtc, now), ct);
        if (usedNow == 0)
        {
            // Revoked by a sign-out or deleted by cleanup since it was read: not a reuse.
            var revokedOrGone = !await db.RefreshTokens.AnyAsync(t => t.Id == stored.Id && t.RevokedAtUtc == null, ct);
            if (revokedOrGone)
            {
                return InvalidRefreshToken;
            }

            await db.RefreshTokens
                .Where(t => t.FamilyId == stored.FamilyId && t.RevokedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, now), ct);
            await transaction.CommitAsync(ct);
            LogReuse(logger, stored.UserId, stored.FamilyId);
            return ReusedRefreshToken;
        }

        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == stored.UserId, ct);
        if (user is null)
        {
            return InvalidRefreshToken;
        }

        var response = AddPair(user, stored.FamilyId, now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return response;
    }

    /// <summary>
    /// Signs out the sign-in a refresh token belongs to by revoking every token in its family.
    /// An unknown token is not an error, so the caller can't use this to test whether a token
    /// exists. Access tokens already issued stay valid until they expire.
    /// </summary>
    public async Task SignOutAsync(string refreshToken, CancellationToken ct)
    {
        var hash = Hash(refreshToken);
        var familyId = await db.RefreshTokens
            .Where(t => t.TokenHash == hash)
            .Select(t => (Guid?)t.FamilyId)
            .SingleOrDefaultAsync(ct);
        if (familyId is null)
        {
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        await RevokeFamilyAsync(familyId.Value, now, ct);

        // A refresh of this family may have been in flight. Under read committed (Postgres's
        // default) the first update waits for that refresh to commit but can't see the token it
        // inserted, so revoke once more with a fresh statement that can.
        await RevokeFamilyAsync(familyId.Value, now, ct);
    }

    private Task<int> RevokeFamilyAsync(Guid familyId, DateTime now, CancellationToken ct) =>
        db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAtUtc, now), ct);

    /// <summary>
    /// Deletes refresh token rows that can no longer do anything: expired ones and revoked ones.
    /// Either kind already answers <c>auth.invalid_refresh_token</c>, the same as a missing row.
    /// Used rows that haven't expired are kept, because presenting one again is how a copied
    /// token is caught.
    /// </summary>
    public async Task<int> DeleteStaleAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return await db.RefreshTokens
            .Where(t => t.ExpiresAtUtc <= now || t.RevokedAtUtc != null)
            .ExecuteDeleteAsync(ct);
    }

    private TokenResponse AddPair(User user, Guid familyId, DateTime now)
    {
        var access = issuer.Issue(user);
        var refreshToken = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var stored = RefreshToken.Create(user.Id, familyId, Hash(refreshToken), now, options.Value.RefreshTokenLifetime);
        db.RefreshTokens.Add(stored);
        return new TokenResponse(access.Token, access.ExpiresAtUtc, refreshToken, stored.ExpiresAtUtc);
    }

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refresh token reused for user {UserId}; revoked token family {FamilyId}")]
    private static partial void LogReuse(ILogger logger, Guid userId, Guid familyId);
}
