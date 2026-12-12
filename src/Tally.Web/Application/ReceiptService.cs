using Microsoft.EntityFrameworkCore;
using Tally.Domain;
using Tally.Web.Infrastructure.Auth;
using Tally.Web.Infrastructure.Data;
using Tally.Web.Infrastructure.Storage;

namespace Tally.Web.Application;

/// <summary>Attaches a receipt file to a claim and reads it back.</summary>
public sealed partial class ReceiptService(
    TallyDbContext db, IReceiptStore store, TimeProvider clock, ILogger<ReceiptService> logger)
{
    private static readonly Error ClaimNotFound = Error.NotFound("claim.not_found", "Claim not found.");
    private static readonly Error ReceiptNotFound = Error.NotFound("receipt.not_found", "This claim has no receipt.");
    private static readonly Error AlreadyAttached = Error.Conflict("receipt.already_attached", "This claim already has a receipt.");
    private static readonly Error ClaimChanged = Error.Conflict(
        "claim.concurrent_update", "Someone else changed this claim while the receipt was uploading. Reload it and try again.");

    /// <summary>
    /// Checks and stores a receipt. <paramref name="content"/> must be seekable: its first bytes
    /// are read to check the file type, then it is stored from the start.
    /// </summary>
    public async Task<Result<ReceiptResponse>> AttachAsync(
        CurrentUser user, Guid claimId, string? fileName, string? contentType, long sizeBytes, Stream content, CancellationToken ct)
    {
        // Tracked, so the save below can check the claim's version and refuse a claim that was
        // approved, rejected or withdrawn while the file was being stored.
        var claim = await db.Claims.SingleOrDefaultAsync(c => c.Id == claimId, ct);
        if (claim is null || (claim.SubmitterId != user.Id && !user.IsApprover))
        {
            return ClaimNotFound;
        }

        if (await db.Receipts.AnyAsync(r => r.ClaimId == claimId, ct))
        {
            return AlreadyAttached;
        }

        // Check the size before reading anything, then only the first bytes to check the type.
        var header = new byte[Receipt.SignatureLength];
        var headerLength = sizeBytes is > 0 and <= Receipt.MaxSizeBytes
            ? await content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct)
            : 0;
        var receipt = Receipt.Create(claim, user.Id, fileName, contentType, sizeBytes, header.AsSpan(0, headerLength), clock);
        if (!receipt.IsSuccess)
        {
            return receipt.Error!;
        }

        content.Seek(0, SeekOrigin.Begin);
        db.Receipts.Add(receipt.Value);

        // Writes the claim's unchanged version with the claim's version as the condition, so the
        // insert fails if the claim changed since it was read.
        db.Entry(claim).Property(c => c.Version).IsModified = true;
        try
        {
            // Inside the try, so a copy that breaks off (cancelled, disk full) leaves no partial file.
            await store.SaveAsync(receipt.Value.StorageKey, content, receipt.Value.ContentType, ct);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            // Nothing refers to the stored file unless the save succeeded. CancellationToken.None,
            // because a cancelled request must still clean up.
            await DeleteStoredFileAsync(receipt.Value.StorageKey);
            if (ex is DbUpdateConcurrencyException)
            {
                return ClaimChanged;
            }

            // Lost a race with another upload for the same claim; the unique index decided.
            if (ex is DbUpdateException && await db.Receipts.AnyAsync(r => r.ClaimId == claimId, CancellationToken.None))
            {
                return AlreadyAttached;
            }

            throw;
        }

        LogAttached(logger, receipt.Value.Id, claimId, user.Id);
        return ToResponse(receipt.Value);
    }

    public async Task<Result<ReceiptFile>> OpenAsync(CurrentUser user, Guid claimId, CancellationToken ct)
    {
        var claim = await db.Claims.AsNoTracking().SingleOrDefaultAsync(c => c.Id == claimId, ct);
        if (claim is null || (claim.SubmitterId != user.Id && !user.IsApprover))
        {
            return ClaimNotFound;
        }

        var receipt = await db.Receipts.AsNoTracking().SingleOrDefaultAsync(r => r.ClaimId == claimId, ct);
        if (receipt is null)
        {
            return ReceiptNotFound;
        }

        var content = await store.OpenReadAsync(receipt.StorageKey, ct);
        return content is null
            ? ReceiptNotFound
            : new ReceiptFile(content, receipt.ContentType, receipt.FileName);
    }

    // A failed delete is logged rather than thrown, so it can't hide why the attach failed.
    private async Task DeleteStoredFileAsync(string key)
    {
        try
        {
            await store.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception ex)
        {
            LogCleanupFailed(logger, ex, key);
        }
    }

    private static ReceiptResponse ToResponse(Receipt r) =>
        new(r.Id, r.ClaimId, r.FileName, r.ContentType, r.SizeBytes, r.UploadedAtUtc);

    [LoggerMessage(Level = LogLevel.Information, Message = "Receipt {ReceiptId} attached to claim {ClaimId} by {UserId}")]
    private static partial void LogAttached(ILogger logger, Guid receiptId, Guid claimId, Guid userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not remove stored receipt file {StorageKey} after a failed attach")]
    private static partial void LogCleanupFailed(ILogger logger, Exception exception, string storageKey);
}

/// <summary>An open receipt file; the caller disposes the stream.</summary>
public sealed record ReceiptFile(Stream Content, string ContentType, string FileName);
