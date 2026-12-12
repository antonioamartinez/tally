namespace Tally.Domain;

/// <summary>
/// The scan or photo of a receipt attached to a claim. The file itself lives in receipt storage
/// under <see cref="StorageKey"/>; this records what it is and who attached it. A claim has at
/// most one, attached by its submitter while the claim is still pending.
/// </summary>
public sealed class Receipt
{
    public const long MaxSizeBytes = 5 * 1024 * 1024;
    public const int MaxFileNameLength = 200;

    // The first bytes every file of each allowed type starts with, so a script renamed to
    // .png is refused whatever the client says it is.
    private static readonly Dictionary<string, byte[]> Signatures = new(StringComparer.Ordinal)
    {
        ["application/pdf"] = "%PDF-"u8.ToArray(),
        ["image/png"] = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A],
        ["image/jpeg"] = [0xFF, 0xD8, 0xFF],
    };

    /// <summary>How many leading bytes <see cref="Create"/> needs to check the file's type.</summary>
    public const int SignatureLength = 8;

    private Receipt() { } // EF Core

    public Guid Id { get; private set; }
    public Guid ClaimId { get; private set; }
    public string FileName { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public long SizeBytes { get; private set; }
    public string StorageKey { get; private set; } = string.Empty;
    public Guid UploadedById { get; private set; }
    public DateTime UploadedAtUtc { get; private set; }

    public static IReadOnlyCollection<string> AllowedContentTypes => Signatures.Keys;

    public static Result<Receipt> Create(
        ExpenseClaim claim,
        Guid uploaderId,
        string? fileName,
        string? contentType,
        long sizeBytes,
        ReadOnlySpan<byte> firstBytes,
        TimeProvider clock)
    {
        if (uploaderId != claim.SubmitterId)
        {
            return Error.Forbidden("receipt.not_owner", "Only the person who submitted a claim can attach its receipt.");
        }

        if (claim.Status != ClaimStatus.Submitted)
        {
            return Error.Conflict("receipt.claim_not_pending", $"A claim that is {claim.Status} can't take a receipt.");
        }

        if (sizeBytes <= 0)
        {
            return Error.Validation("receipt.empty", "The receipt file is empty.");
        }

        if (sizeBytes > MaxSizeBytes)
        {
            return Error.Validation("receipt.too_large", $"A receipt can be at most {MaxSizeBytes / (1024 * 1024)} MB.");
        }

        var type = (contentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (!Signatures.TryGetValue(type, out var signature))
        {
            return Error.Validation(
                "receipt.type_unsupported", $"A receipt must be one of: {string.Join(", ", AllowedContentTypes)}.");
        }

        if (!firstBytes.StartsWith(signature))
        {
            return Error.Validation("receipt.content_mismatch", $"The file's contents are not {type}.");
        }

        var now = clock.GetUtcNow();
        var id = Guid.CreateVersion7(now);
        return new Receipt
        {
            Id = id,
            ClaimId = claim.Id,
            FileName = CleanFileName(fileName),
            ContentType = type,
            SizeBytes = sizeBytes,
            StorageKey = $"claims/{claim.Id:N}/{id:N}",
            UploadedById = uploaderId,
            UploadedAtUtc = now.UtcDateTime,
        };
    }

    // Keep only the last path segment and printable characters; the name is shown and sent
    // back in Content-Disposition, never used as a path.
    private static string CleanFileName(string? fileName)
    {
        var name = (fileName ?? string.Empty).Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        name = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length > MaxFileNameLength)
        {
            name = name[..MaxFileNameLength];
        }

        return name.Length == 0 ? "receipt" : name;
    }
}
