namespace Tally.Web.Infrastructure.Storage;

/// <summary>
/// Where receipt files live. Keys are made by the app (see Receipt.StorageKey) and look like
/// <c>claims/{claim id}/{receipt id}</c>. A key is written once and never overwritten.
/// </summary>
public interface IReceiptStore
{
    /// <summary>Stores the content under a new key. Fails if something is already stored there.</summary>
    Task SaveAsync(string key, Stream content, string contentType, CancellationToken ct);

    /// <summary>Opens the stored content for reading, or returns null if nothing is stored under the key.</summary>
    Task<Stream?> OpenReadAsync(string key, CancellationToken ct);

    /// <summary>Removes the content if it exists.</summary>
    Task DeleteAsync(string key, CancellationToken ct);
}
