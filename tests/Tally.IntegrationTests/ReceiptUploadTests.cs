using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Tally.Domain;
using Tally.Web.Application;
using Tally.Web.Infrastructure.Auth;
using Tally.Web.Infrastructure.Data;
using Tally.Web.Infrastructure.Storage;

namespace Tally.IntegrationTests;

public sealed class ReceiptUploadTests(TallyAppFactory app) : IClassFixture<TallyAppFactory>
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly byte[] Pdf = "%PDF-1.7\nfake receipt body\n%%EOF"u8.ToArray();

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_submitter_attaches_a_receipt_and_an_approver_downloads_the_same_bytes()
    {
        var employee = await app.ClientForAsync(await app.CreateUserAsync());
        var approver = await app.ClientForAsync(await app.CreateUserAsync(UserRole.Approver));
        var claim = await Submit(employee);

        var created = await Upload(employee, claim.Id, Pdf, "application/pdf", "taxi.pdf");
        var receipt = await created.ReadAsync<ReceiptResponse>(HttpStatusCode.Created);
        Assert.Equal("taxi.pdf", receipt.FileName);
        Assert.Equal(Pdf.Length, receipt.SizeBytes);

        using var download = await approver.GetAsync($"/api/claims/{claim.Id}/receipt", Ct);
        await download.ShouldHaveStatusAsync(HttpStatusCode.OK);
        Assert.Equal(Pdf, await download.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("application/pdf", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task A_claim_takes_one_receipt()
    {
        var employee = await app.ClientForAsync(await app.CreateUserAsync());
        var claim = await Submit(employee);
        await (await Upload(employee, claim.Id, Pdf, "application/pdf")).ShouldHaveStatusAsync(HttpStatusCode.Created);

        var second = await Upload(employee, claim.Id, Pdf, "application/pdf");

        await second.ShouldBeProblemAsync(HttpStatusCode.Conflict, "receipt.already_attached");
    }

    [Fact]
    public async Task Other_employees_can_neither_attach_nor_read_a_receipt()
    {
        var owner = await app.ClientForAsync(await app.CreateUserAsync());
        var stranger = await app.ClientForAsync(await app.CreateUserAsync());
        var claim = await Submit(owner);
        await (await Upload(owner, claim.Id, Pdf, "application/pdf")).ShouldHaveStatusAsync(HttpStatusCode.Created);

        await (await Upload(stranger, claim.Id, Pdf, "application/pdf")).ShouldBeProblemAsync(HttpStatusCode.NotFound, "claim.not_found");
        await (await stranger.GetAsync($"/api/claims/{claim.Id}/receipt", Ct)).ShouldBeProblemAsync(HttpStatusCode.NotFound, "claim.not_found");
    }

    [Fact]
    public async Task An_approver_cannot_attach_a_receipt_to_someone_elses_claim()
    {
        var employee = await app.ClientForAsync(await app.CreateUserAsync());
        var approver = await app.ClientForAsync(await app.CreateUserAsync(UserRole.Approver));
        var claim = await Submit(employee);

        var response = await Upload(approver, claim.Id, Pdf, "application/pdf");

        await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "receipt.not_owner");
    }

    [Fact]
    public async Task A_file_whose_contents_are_not_its_declared_type_is_refused_and_not_stored()
    {
        var employee = await app.ClientForAsync(await app.CreateUserAsync());
        var claim = await Submit(employee);

        var response = await Upload(employee, claim.Id, "<script>alert(1)</script>"u8.ToArray(), "image/png", "photo.png");

        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "receipt.content_mismatch");
        await (await employee.GetAsync($"/api/claims/{claim.Id}/receipt", Ct)).ShouldBeProblemAsync(HttpStatusCode.NotFound, "receipt.not_found");
    }

    [Fact]
    public async Task A_file_over_the_size_limit_is_refused()
    {
        var employee = await app.ClientForAsync(await app.CreateUserAsync());
        var claim = await Submit(employee);
        var tooBig = new byte[Receipt.MaxSizeBytes + 1];
        Pdf.CopyTo(tooBig, 0);

        var response = await Upload(employee, claim.Id, tooBig, "application/pdf");

        await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "receipt.too_large");
    }

    [Fact]
    public async Task A_claim_approved_while_the_file_is_stored_gets_no_receipt_and_the_file_is_removed()
    {
        var owner = await app.CreateUserAsync();
        var employee = await app.ClientForAsync(owner);
        var approver = await app.ClientForAsync(await app.CreateUserAsync(UserRole.Approver));
        var claim = await Submit(employee);

        // The approval lands after the service has read the pending claim and stored the file.
        var store = new MemoryStore
        {
            AfterSave = async () => await (await approver.PostAsJsonAsync($"/api/claims/{claim.Id}/approve", new { }, Ct))
                .ShouldHaveStatusAsync(HttpStatusCode.OK),
        };
        await using var scope = app.Services.CreateAsyncScope();
        var result = await Attach(scope.ServiceProvider.GetRequiredService<TallyDbContext>(), store, owner, claim.Id, Ct);

        Assert.False(result.IsSuccess);
        Assert.Equal("claim.concurrent_update", result.Error!.Code);
        Assert.Empty(store.Files);
        Assert.False(await app.WithDbAsync(db => db.Receipts.AnyAsync(r => r.ClaimId == claim.Id, Ct)));
    }

    [Fact]
    public async Task A_save_failure_that_is_not_a_duplicate_is_rethrown_and_the_file_is_removed()
    {
        var owner = await app.CreateUserAsync();
        var claim = await Submit(await app.ClientForAsync(owner));
        using var failing = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.ConfigureDbContext<SqliteTallyDbContext>(o => o.AddInterceptors(new FailReceiptInsert()));
            s.ConfigureDbContext<PostgresTallyDbContext>(o => o.AddInterceptors(new FailReceiptInsert()));
        }));
        var store = new MemoryStore();

        await using var scope = failing.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TallyDbContext>();
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => Attach(db, store, owner, claim.Id, Ct));

        Assert.Equal(FailReceiptInsert.Message, error.Message);
        Assert.Empty(store.Files);
    }

    [Fact]
    public async Task A_request_cancelled_during_the_save_leaves_no_stored_file()
    {
        var owner = await app.CreateUserAsync();
        var claim = await Submit(await app.ClientForAsync(owner));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        // The client goes away after the file is stored and before the row is saved.
        var store = new MemoryStore { AfterSave = () => cancel.CancelAsync() };
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TallyDbContext>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Attach(db, store, owner, claim.Id, cancel.Token));

        Assert.Empty(store.Files);
        Assert.False(await app.WithDbAsync(db => db.Receipts.AnyAsync(r => r.ClaimId == claim.Id, Ct)));
    }

    [Fact]
    public async Task An_upload_that_loses_the_race_for_a_claim_gets_already_attached_and_its_file_is_removed()
    {
        var owner = await app.CreateUserAsync();
        var employee = await app.ClientForAsync(owner);
        var claim = await Submit(employee);

        // Another upload for the same claim lands after this one has checked for a receipt and
        // stored its file, so only the unique index can turn this one away.
        var store = new MemoryStore
        {
            AfterSave = async () => await (await Upload(employee, claim.Id, Pdf, "application/pdf"))
                .ShouldHaveStatusAsync(HttpStatusCode.Created),
        };
        await using var scope = app.Services.CreateAsyncScope();
        var result = await Attach(scope.ServiceProvider.GetRequiredService<TallyDbContext>(), store, owner, claim.Id, Ct);

        Assert.False(result.IsSuccess);
        Assert.Equal("receipt.already_attached", result.Error!.Code);
        Assert.Empty(store.Files);
        Assert.Equal(1, await app.WithDbAsync(db => db.Receipts.CountAsync(r => r.ClaimId == claim.Id, Ct)));
    }

    [Fact]
    public async Task A_copy_that_breaks_off_leaves_no_partial_file_on_disk()
    {
        var owner = await app.CreateUserAsync();
        var claim = await Submit(await app.ClientForAsync(owner));
        var root = Path.Combine(Path.GetTempPath(), $"tally-partial-{Guid.NewGuid():N}");
        try
        {
            var store = new LocalDiskReceiptStore(root);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TallyDbContext>();

            await Assert.ThrowsAsync<IOException>(() => Attach(db, store, owner, claim.Id, Ct, new BreaksDuringCopy(Pdf)));

            Assert.Empty(Directory.Exists(root) ? Directory.GetFiles(root, "*", SearchOption.AllDirectories) : []);
            Assert.False(await app.WithDbAsync(db => db.Receipts.AnyAsync(r => r.ClaimId == claim.Id, Ct)));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task A_cleanup_that_fails_does_not_hide_why_the_attach_failed()
    {
        var owner = await app.CreateUserAsync();
        var employee = await app.ClientForAsync(owner);
        var approver = await app.ClientForAsync(await app.CreateUserAsync(UserRole.Approver));
        var claim = await Submit(employee);

        var store = new MemoryStore
        {
            AfterSave = async () => await (await approver.PostAsJsonAsync($"/api/claims/{claim.Id}/approve", new { }, Ct))
                .ShouldHaveStatusAsync(HttpStatusCode.OK),
            FailDelete = true,
        };
        await using var scope = app.Services.CreateAsyncScope();
        var result = await Attach(scope.ServiceProvider.GetRequiredService<TallyDbContext>(), store, owner, claim.Id, Ct);

        Assert.False(result.IsSuccess);
        Assert.Equal("claim.concurrent_update", result.Error!.Code);
    }

    private static Task<Result<ReceiptResponse>> Attach(
        TallyDbContext db, IReceiptStore store, TestUser owner, Guid claimId, CancellationToken ct, Stream? content = null)
    {
        var service = new ReceiptService(db, store, TimeProvider.System, NullLogger<ReceiptService>.Instance);
        return service.AttachAsync(
            new CurrentUser(owner.Id, owner.Role), claimId, "taxi.pdf", "application/pdf", Pdf.Length, content ?? new MemoryStream(Pdf), ct);
    }

    private async Task<HttpResponseMessage> Upload(HttpClient client, Guid claimId, byte[] bytes, string contentType, string fileName = "receipt.pdf")
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        return await client.PostAsync($"/api/claims/{claimId}/receipt", form, Ct);
    }

    private async Task<ClaimResponse> Submit(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/claims", new
        {
            description = "Taxi",
            category = "Travel",
            amount = 25m,
            currency = "USD",
            incurredOn = Today,
        }, Ct);
        return await response.ReadAsync<ClaimResponse>(HttpStatusCode.Created);
    }

    /// <summary>Keeps files in memory and can run something right after a file is stored.</summary>
    private sealed class MemoryStore : IReceiptStore
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        public Func<Task>? AfterSave { get; init; }

        public async Task SaveAsync(string key, Stream content, string contentType, CancellationToken ct)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, ct);
            Files.Add(key, copy.ToArray());
            if (AfterSave is not null)
            {
                await AfterSave();
            }
        }

        public Task<Stream?> OpenReadAsync(string key, CancellationToken ct) =>
            Task.FromResult<Stream?>(Files.TryGetValue(key, out var bytes) ? new MemoryStream(bytes) : null);

        public bool FailDelete { get; init; }

        public Task DeleteAsync(string key, CancellationToken ct)
        {
            if (FailDelete)
            {
                throw new IOException("Simulated storage failure.");
            }

            Files.Remove(key);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Reads normally until it is rewound for the copy, then hands over a few bytes and fails,
    /// the way a full disk or a dropped connection would part way through.
    /// </summary>
    private sealed class BreaksDuringCopy(byte[] bytes) : MemoryStream(bytes)
    {
        private bool _copying;
        private int _copyReads;

        public override long Seek(long offset, SeekOrigin loc)
        {
            _copying = true;
            return base.Seek(offset, loc);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_copying && _copyReads++ > 0)
            {
                throw new IOException("Simulated failure part way through the copy.");
            }

            return base.ReadAsync(_copying ? buffer[..4] : buffer, cancellationToken);
        }
    }

    /// <summary>Fails any save that inserts a receipt, the way a lost connection or a broken constraint would.</summary>
    private sealed class FailReceiptInsert : SaveChangesInterceptor
    {
        public const string Message = "Simulated database failure.";

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Receipt>().Any(e => e.State == EntityState.Added))
            {
                throw new DbUpdateException(Message);
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
