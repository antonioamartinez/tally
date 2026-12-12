using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Tally.Web.Infrastructure.Storage;

/// <summary>Keeps receipts as blobs in one Azure Storage container, named by their key.</summary>
public sealed class AzureBlobReceiptStore(BlobContainerClient container) : IReceiptStore
{
    public async Task SaveAsync(string key, Stream content, string contentType, CancellationToken ct)
    {
        var options = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType },

            // Never overwrite: a key is written once.
            Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
        };
        await container.GetBlobClient(key).UploadAsync(content, options, ct);
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        try
        {
            var download = await container.GetBlobClient(key).DownloadStreamingAsync(cancellationToken: ct);
            return download.Value.Content;
        }
        catch (RequestFailedException ex) when (ex.Status == StatusCodes.Status404NotFound)
        {
            return null;
        }
    }

    public async Task DeleteAsync(string key, CancellationToken ct) =>
        await container.GetBlobClient(key).DeleteIfExistsAsync(cancellationToken: ct);
}
