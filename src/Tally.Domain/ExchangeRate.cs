namespace Tally.Domain;

/// <summary>
/// How many units of <see cref="BaseCurrency"/> one unit of <see cref="Currency"/> is worth.
/// Reports use it to turn approved amounts into one total, and only while its base currency is
/// the one reports are configured for. Rates are edited by hand; there is no feed and
/// no history, so a report always uses the rate as it stands now.
/// </summary>
public sealed class ExchangeRate
{
    public const int MaxDecimalPlaces = 8;
    public const decimal MaxRate = 1_000_000m;

    private ExchangeRate() { } // EF Core

    public string Currency { get; private set; } = string.Empty;

    /// <summary>The currency the rate is in units of; written each time the rate is set.</summary>
    public string BaseCurrency { get; private set; } = string.Empty;

    public decimal RateToBase { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Who set the rate; null for the seeded rates.</summary>
    public Guid? UpdatedById { get; private set; }

    public static Result<ExchangeRate> Create(string currency, string baseCurrency, decimal rateToBase, DateTime updatedAtUtc)
    {
        foreach (var code in new[] { currency, baseCurrency })
        {
            if (!Money.SupportedCurrencies.Contains(code))
            {
                return Error.Validation("money.currency_unsupported", $"Currency '{code}' is not supported.");
            }
        }

        var check = Validate(rateToBase);
        return check.IsSuccess
            ? new ExchangeRate { Currency = currency, BaseCurrency = baseCurrency, RateToBase = rateToBase, UpdatedAtUtc = updatedAtUtc }
            : check.Error!;
    }

    public Result Update(decimal rateToBase, string baseCurrency, Guid updatedById, TimeProvider clock)
    {
        if (Currency == baseCurrency)
        {
            return Error.Validation("rate.base_fixed", $"{baseCurrency} is the base currency; its rate is always 1.");
        }

        var check = Validate(rateToBase);
        if (!check.IsSuccess)
        {
            return check;
        }

        RateToBase = rateToBase;
        BaseCurrency = baseCurrency;
        UpdatedById = updatedById;
        UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
        return Result.Success();
    }

    /// <summary>Converts an amount in this currency to the base currency, rounded to the base currency's minor unit.</summary>
    public decimal ToBase(decimal amount, string baseCurrency) =>
        Math.Round(amount * RateToBase, Money.DecimalPlaces(baseCurrency), MidpointRounding.AwayFromZero);

    private static Result Validate(decimal rate)
    {
        if (rate <= 0 || rate > MaxRate)
        {
            return Error.Validation("rate.out_of_range", $"A rate must be greater than 0 and at most {MaxRate:N0}.");
        }

        return decimal.Round(rate, MaxDecimalPlaces) == rate
            ? Result.Success()
            : Error.Validation("rate.too_precise", $"A rate can have at most {MaxDecimalPlaces} decimal places.");
    }
}
