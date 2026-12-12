using Microsoft.Extensions.Time.Testing;
using Tally.Domain;

namespace Tally.UnitTests;

public sealed class ReceiptTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 17, 30, 0, TimeSpan.Zero);
    private static readonly byte[] Pdf = "%PDF-1.7\n"u8.ToArray();
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly FakeTimeProvider _clock = new(Now);
    private readonly Guid _employee = Guid.NewGuid();

    [Fact]
    public void Attaching_a_pdf_to_a_pending_claim_records_it_under_the_claim()
    {
        var claim = NewClaim();

        var receipt = Receipt.Create(claim, _employee, @"C:\scans\taxi.pdf", "application/pdf", 1234, Pdf, _clock);

        Assert.True(receipt.IsSuccess);
        Assert.Equal("taxi.pdf", receipt.Value.FileName);
        Assert.Equal("application/pdf", receipt.Value.ContentType);
        Assert.Equal(claim.Id, receipt.Value.ClaimId);
        Assert.Equal($"claims/{claim.Id:N}/{receipt.Value.Id:N}", receipt.Value.StorageKey);
        Assert.Equal(Now.UtcDateTime, receipt.Value.UploadedAtUtc);
    }

    [Fact]
    public void Only_the_submitter_can_attach_a_receipt()
    {
        var result = Receipt.Create(NewClaim(), Guid.NewGuid(), "taxi.pdf", "application/pdf", 1234, Pdf, _clock);

        Assert.Equal("receipt.not_owner", result.Error?.Code);
    }

    [Fact]
    public void A_decided_claim_takes_no_receipt()
    {
        var claim = NewClaim();
        Assert.True(claim.Withdraw(_employee).IsSuccess);

        var result = Receipt.Create(claim, _employee, "taxi.pdf", "application/pdf", 1234, Pdf, _clock);

        Assert.Equal("receipt.claim_not_pending", result.Error?.Code);
    }

    [Theory]
    [InlineData(0, "receipt.empty")]
    [InlineData(Receipt.MaxSizeBytes + 1, "receipt.too_large")]
    public void The_size_must_be_within_the_limit(long size, string code)
    {
        Assert.Equal(code, Receipt.Create(NewClaim(), _employee, "taxi.pdf", "application/pdf", size, Pdf, _clock).Error?.Code);
    }

    [Fact]
    public void Only_pdf_png_and_jpeg_are_accepted()
    {
        var result = Receipt.Create(NewClaim(), _employee, "taxi.html", "text/html", 1234, "<html>"u8, _clock);

        Assert.Equal("receipt.type_unsupported", result.Error?.Code);
    }

    [Fact]
    public void The_contents_must_match_the_declared_type()
    {
        var result = Receipt.Create(NewClaim(), _employee, "taxi.png", "image/png", 1234, Pdf, _clock);

        Assert.Equal("receipt.content_mismatch", result.Error?.Code);
        Assert.True(Receipt.Create(NewClaim(), _employee, "taxi.png", "IMAGE/PNG", 1234, Png, _clock).IsSuccess);
    }

    private ExpenseClaim NewClaim() => ExpenseClaim.Submit(
        _employee, "Taxi", ExpenseCategory.Travel, Money.Create(25m, "USD").Value, DateOnly.FromDateTime(Now.UtcDateTime), _clock).Value;
}
