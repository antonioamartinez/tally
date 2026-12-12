using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Tally.Domain;
using Tally.Web.Application;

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
}
