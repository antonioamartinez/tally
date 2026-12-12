namespace Tally.Web.Infrastructure.Storage;

public enum ReceiptStoreKind
{
    LocalDisk,
    AzureBlob,
}

public sealed class ReceiptStorageOptions
{
    public const string Section = "Receipts";

    public ReceiptStoreKind Store { get; set; } = ReceiptStoreKind.LocalDisk;

    /// <summary>Folder for <see cref="ReceiptStoreKind.LocalDisk"/>, relative to the content root unless absolute.</summary>
    public string LocalPath { get; set; } = "App_Data/receipts";

    /// <summary>Connection string for <see cref="ReceiptStoreKind.AzureBlob"/>. Supply it through the environment.</summary>
    public string? AzureBlobConnectionString { get; set; }

    /// <summary>Container for <see cref="ReceiptStoreKind.AzureBlob"/>. It must already exist.</summary>
    public string AzureBlobContainer { get; set; } = "receipts";
}
