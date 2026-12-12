using Microsoft.Extensions.Time.Testing;
using Tally.Domain;

namespace Tally.UnitTests;

public sealed class ExchangeRateTests
{
    private static readonly DateTime Seeded = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 6, 15, 17, 30, 0, TimeSpan.Zero));

    [Fact]
    public void Converts_into_the_base_currency_rounded_to_its_minor_unit()
    {
        var yen = ExchangeRate.Create("JPY", 0.0067m, Seeded).Value;

        Assert.Equal(6.70m, yen.ToBase(1000m, "USD"));
        Assert.Equal(0.01m, yen.ToBase(1m, "USD")); // 0.0067 rounds up to a cent
        Assert.Equal(7m, ExchangeRate.Create("USD", 149.5m, Seeded).Value.ToBase(0.05m, "JPY")); // 7.475 yen to whole yen
    }

    [Fact]
    public void Updating_a_rate_records_who_and_when()
    {
        var euro = ExchangeRate.Create("EUR", 1.10m, Seeded).Value;
        var approver = Guid.NewGuid();

        Assert.True(euro.Update(1.0825m, "USD", approver, _clock).IsSuccess);

        Assert.Equal(1.0825m, euro.RateToBase);
        Assert.Equal(approver, euro.UpdatedById);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, euro.UpdatedAtUtc);
    }

    [Theory]
    [InlineData(0, "rate.out_of_range")]
    [InlineData(-1, "rate.out_of_range")]
    [InlineData(1_000_001, "rate.out_of_range")]
    [InlineData(0.000000001, "rate.too_precise")]
    public void Rates_must_be_positive_bounded_and_not_too_precise(decimal rate, string code)
    {
        var euro = ExchangeRate.Create("EUR", 1.10m, Seeded).Value;

        Assert.Equal(code, euro.Update(rate, "USD", Guid.NewGuid(), _clock).Error?.Code);
        Assert.Equal(1.10m, euro.RateToBase);
    }

    [Fact]
    public void The_base_currency_rate_cannot_be_changed()
    {
        var dollar = ExchangeRate.Create("USD", 1m, Seeded).Value;

        Assert.Equal("rate.base_fixed", dollar.Update(2m, "USD", Guid.NewGuid(), _clock).Error?.Code);
    }

    [Fact]
    public void Only_supported_currencies_have_rates()
    {
        Assert.Equal("money.currency_unsupported", ExchangeRate.Create("XYZ", 1m, Seeded).Error?.Code);
    }
}
