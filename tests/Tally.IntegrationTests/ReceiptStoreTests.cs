using System.Diagnostics.CodeAnalysis;
using Azure;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Tally.Web.Infrastructure.Storage;

namespace Tally.IntegrationTests;

// The storage adapters on their own, without starting the app. The Azure adapter runs against
// an in-memory stand-in for a blob container; nothing here talks to Azure or an emulator.

public sealed class LocalDiskReceiptStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tally-store-{Guid.NewGuid():N}");

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Stores_reads_back_and_deletes_a_file()
    {
        var store = new LocalDiskReceiptStore(_root);

        await store.SaveAsync("claims/abc/def", new MemoryStream([1, 2, 3]), "application/pdf", Ct);
        await using (var read = await store.OpenReadAsync("claims/abc/def", Ct))
        {
            Assert.Equal([1, 2, 3], await ReadAll(read!));
        }

        await store.DeleteAsync("claims/abc/def", Ct);
        Assert.Null(await store.OpenReadAsync("claims/abc/def", Ct));
    }

    [Fact]
    public async Task Never_overwrites_a_key()
    {
        var store = new LocalDiskReceiptStore(_root);
        await store.SaveAsync("claims/abc/def", new MemoryStream([1]), "application/pdf", Ct);

        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync("claims/abc/def", new MemoryStream([2]), "application/pdf", Ct));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("/etc/passwd")]
    [InlineData("claims/../../outside")]
    public async Task Refuses_keys_that_could_leave_its_folder(string key)
    {
        var store = new LocalDiskReceiptStore(_root);

        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(key, new MemoryStream([1]), "application/pdf", Ct));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    internal static async Task<byte[]> ReadAll(Stream stream)
    {
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }
}

public sealed class AzureBlobReceiptStoreTests
{
    private readonly FakeContainer _container = new();

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Uploads_with_the_content_type_and_never_overwrites()
    {
        var store = new AzureBlobReceiptStore(_container);

        await store.SaveAsync("claims/abc/def", new MemoryStream([1, 2, 3]), "image/png", Ct);

        var blob = _container.Blobs["claims/abc/def"];
        Assert.Equal([1, 2, 3], blob.Content);
        Assert.Equal("image/png", blob.Options.HttpHeaders.ContentType);
        Assert.Equal(ETag.All, blob.Options.Conditions.IfNoneMatch);
    }

    [Fact]
    public async Task Reads_back_a_stored_blob_and_returns_null_for_a_missing_one()
    {
        var store = new AzureBlobReceiptStore(_container);
        await store.SaveAsync("claims/abc/def", new MemoryStream([4, 5]), "application/pdf", Ct);

        await using (var read = await store.OpenReadAsync("claims/abc/def", Ct))
        {
            Assert.Equal([4, 5], await LocalDiskReceiptStoreTests.ReadAll(read!));
        }

        Assert.Null(await store.OpenReadAsync("claims/abc/missing", Ct));
    }

    [Fact]
    public async Task Deletes_a_blob_and_ignores_one_that_is_gone()
    {
        var store = new AzureBlobReceiptStore(_container);
        await store.SaveAsync("claims/abc/def", new MemoryStream([1]), "application/pdf", Ct);

        await store.DeleteAsync("claims/abc/def", Ct);
        await store.DeleteAsync("claims/abc/def", Ct);

        Assert.Empty(_container.Blobs);
    }

    private sealed record StoredBlob(byte[] Content, BlobUploadOptions Options);

    // BlobContainerClient and BlobClient have protected constructors and virtual members so
    // they can be stood in for in tests; these keep blobs in a dictionary.
    private sealed class FakeContainer : BlobContainerClient
    {
        public Dictionary<string, StoredBlob> Blobs { get; } = new(StringComparer.Ordinal);

        public override BlobClient GetBlobClient(string blobName) => new FakeBlob(this, blobName);
    }

    private sealed class FakeBlob(FakeContainer container, string name) : BlobClient
    {
        public override async Task<Response<BlobContentInfo>> UploadAsync(
            Stream content, BlobUploadOptions options, CancellationToken cancellationToken = default)
        {
            if (options.Conditions?.IfNoneMatch == ETag.All && container.Blobs.ContainsKey(name))
            {
                throw new RequestFailedException(409, "BlobAlreadyExists");
            }

            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, cancellationToken);
            container.Blobs[name] = new StoredBlob(copy.ToArray(), options);
            return Response.FromValue(BlobsModelFactory.BlobContentInfo(ETag.All, DateTimeOffset.UtcNow, null, null, null, null, 0), new FakeResponse(201));
        }

        public override Task<Response<BlobDownloadStreamingResult>> DownloadStreamingAsync(
            BlobDownloadOptions? options = default, CancellationToken cancellationToken = default)
        {
            if (!container.Blobs.TryGetValue(name, out var blob))
            {
                throw new RequestFailedException(404, "BlobNotFound");
            }

            var result = BlobsModelFactory.BlobDownloadStreamingResult(new MemoryStream(blob.Content), BlobsModelFactory.BlobDownloadDetails());
            return Task.FromResult(Response.FromValue(result, new FakeResponse(200)));
        }

        public override Task<Response<bool>> DeleteIfExistsAsync(
            DeleteSnapshotsOption snapshotsOption = default, BlobRequestConditions? conditions = default, CancellationToken cancellationToken = default) =>
            Task.FromResult(Response.FromValue(container.Blobs.Remove(name), new FakeResponse(202)));
    }

    private sealed class FakeResponse(int status) : Response
    {
        public override int Status => status;
        public override string ReasonPhrase => string.Empty;
        public override Stream? ContentStream { get; set; }
        public override string ClientRequestId { get; set; } = string.Empty;

        public override void Dispose() { }

        protected override bool ContainsHeader(string name) => false;

        protected override IEnumerable<HttpHeader> EnumerateHeaders() => [];

        protected override bool TryGetHeader(string name, [NotNullWhen(true)] out string? value)
        {
            value = null;
            return false;
        }

        protected override bool TryGetHeaderValues(string name, [NotNullWhen(true)] out IEnumerable<string>? values)
        {
            values = null;
            return false;
        }
    }
}
