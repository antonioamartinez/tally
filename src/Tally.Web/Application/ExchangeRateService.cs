using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Tally.Domain;
using Tally.Web.Infrastructure.Auth;
using Tally.Web.Infrastructure.Data;

namespace Tally.Web.Application;

/// <summary>Reads and edits the rate table that reports use to convert into the base currency.</summary>
public sealed partial class ExchangeRateService(
    TallyDbContext db, IOptions<ReportingOptions> options, TimeProvider clock, ILogger<ExchangeRateService> logger)
{
    public async Task<IReadOnlyList<ExchangeRateResponse>> ListAsync(CancellationToken ct)
    {
        var rates = await db.ExchangeRates.AsNoTracking().OrderBy(r => r.Currency).ToListAsync(ct);
        return rates.Select(ToResponse).ToList();
    }

    public async Task<Result<ExchangeRateResponse>> UpdateAsync(CurrentUser user, string currency, decimal rateToBase, CancellationToken ct)
    {
        var code = currency.Trim().ToUpperInvariant();
        var rate = await db.ExchangeRates.SingleOrDefaultAsync(r => r.Currency == code, ct);
        if (rate is null)
        {
            return Error.NotFound("rate.not_found", $"There is no rate for '{currency}'.");
        }

        var result = rate.Update(rateToBase, options.Value.BaseCurrency, user.Id, clock);
        if (!result.IsSuccess)
        {
            return result.Error!;
        }

        await db.SaveChangesAsync(ct);
        LogUpdated(logger, code, rateToBase, user.Id);
        return ToResponse(rate);
    }

    // The base currency's own rate is always 1; every other row shows the base it was set against.
    private ExchangeRateResponse ToResponse(ExchangeRate r) =>
        r.Currency == options.Value.BaseCurrency
            ? new(r.Currency, r.Currency, 1m, r.UpdatedAtUtc, r.UpdatedById)
            : new(r.Currency, r.BaseCurrency, r.RateToBase, r.UpdatedAtUtc, r.UpdatedById);

    [LoggerMessage(Level = LogLevel.Information, Message = "Exchange rate for {Currency} set to {Rate} by {UserId}")]
    private static partial void LogUpdated(ILogger logger, string currency, decimal rate, Guid userId);
}
