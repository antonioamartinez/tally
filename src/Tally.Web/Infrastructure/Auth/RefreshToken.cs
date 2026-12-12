namespace Tally.Web.Infrastructure.Auth;

/// <summary>
/// A refresh token as the database keeps it: a hash, never the token itself. Every token
/// belongs to a family that starts at sign-in; each refresh uses up one token and issues the
/// next in the same family. Presenting a used token again means it was copied, so the whole
/// family is revoked.
/// </summary>
public sealed class RefreshToken
{
    private RefreshToken() { } // EF Core

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public Guid FamilyId { get; private set; }

    /// <summary>Lowercase hex SHA-256 of the token.</summary>
    public string TokenHash { get; private set; } = string.Empty;

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }

    /// <summary>Set when the token is exchanged for a new one. A token can be used once.</summary>
    public DateTime? UsedAtUtc { get; private set; }

    /// <summary>Set on every token in the family when a used token is presented again.</summary>
    public DateTime? RevokedAtUtc { get; private set; }

    public static RefreshToken Create(Guid userId, Guid familyId, string tokenHash, DateTime nowUtc, TimeSpan lifetime) => new()
    {
        Id = Guid.CreateVersion7(),
        UserId = userId,
        FamilyId = familyId,
        TokenHash = tokenHash,
        CreatedAtUtc = nowUtc,
        ExpiresAtUtc = nowUtc.Add(lifetime),
    };
}
