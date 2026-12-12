using Azure.Storage.Blobs;

namespace Tally.Web.Infrastructure.Storage;

public static class StorageServiceCollectionExtensions
{
    public static IServiceCollection AddTallyReceiptStorage(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var options = configuration.GetSection(ReceiptStorageOptions.Section).Get<ReceiptStorageOptions>() ?? new ReceiptStorageOptions();

        IReceiptStore store = options.Store switch
        {
            ReceiptStoreKind.LocalDisk => new LocalDiskReceiptStore(Path.GetFullPath(options.LocalPath, environment.ContentRootPath)),
            ReceiptStoreKind.AzureBlob => new AzureBlobReceiptStore(new BlobContainerClient(
                string.IsNullOrWhiteSpace(options.AzureBlobConnectionString)
                    ? throw new InvalidOperationException("Receipts:AzureBlobConnectionString is required for the AzureBlob receipt store.")
                    : options.AzureBlobConnectionString,
                options.AzureBlobContainer)),
            _ => throw new InvalidOperationException($"Unsupported receipt store '{options.Store}'."),
        };

        return services.AddSingleton(store);
    }
}
