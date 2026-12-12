using System.Net;
using System.Net.Http.Json;
using Tally.Domain;
using Tally.Web.Application;

namespace Tally.IntegrationTests;

public sealed class ExchangeRateTests(TallyAppFactory app) : IClassFixture<TallyAppFactory>
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_supported_currency_starts_with_a_seeded_rate()
    {
        var approver = await app.ClientForAsync(await app.CreateUserAsync(UserRole.Approver));

        var rates = await (await approver.GetAsync("/api/exchange-rates", Ct)).ReadAsync<List<ExchangeRateResponse>>(HttpStatusCode.OK);

        Assert.Equal(Money.SupportedCurrencies.Order(), rates.Select(r => r.Currency));
        Assert.All(rates, r => Assert.Equal("USD", r.BaseCurrency));
        Assert.Equal(1m, rates.Single(r => r.Currency == "USD").RateToBase);
        Assert.All(rates, r => Assert.True(r.RateToBase > 0));
    }

    [Fact]
    public async Task Report_rows_are_converted_into_the_base_currency_with_the_current_rates()
    {
        await using var isolated = new TallyAppFactory();
        var employee = await isolated.ClientForAsync(await isolated.CreateUserAsync());
        var approverUser = await isolated.CreateUserAsync(UserRole.Approver);
        var approver = await isolated.ClientForAsync(approverUser);

        foreach (var (amount, currency, category) in new[] { (10m, "USD", "Meals"), (1000m, "JPY", "Meals"), (20m, "EUR", "Travel") })
        {
            var created = await employee.PostAsJsonAsync(
                "/api/claims", new { description = "Trip", category, amount, currency, incurredOn = Today }, Ct);
            var claim = await created.ReadAsync<ClaimResponse>(HttpStatusCode.Created);
            await (await approver.PostAsJsonAsync($"/api/claims/{claim.Id}/approve", new { }, Ct)).ShouldHaveStatusAsync(HttpStatusCode.OK);
        }

        var updated = await (await approver.PutAsJsonAsync("/api/exchange-rates/jpy", new { rateToBase = 0.0065m }, Ct))
            .ReadAsync<ExchangeRateResponse>(HttpStatusCode.OK);
        Assert.Equal(0.0065m, updated.RateToBase);
        Assert.Equal(approverUser.Id, updated.UpdatedById);

        var url = $"/api/reports/approved-totals?from={Today.AddDays(-1):yyyy-MM-dd}&to={Today:yyyy-MM-dd}";
        var totals = await (await approver.GetAsync(url, Ct)).ReadAsync<List<CategoryTotal>>(HttpStatusCode.OK);

        Assert.Equal(
            [
                new CategoryTotal(ExpenseCategory.Travel, "EUR", 20m, 1, "USD", 22.00m),
                new CategoryTotal(ExpenseCategory.Meals, "JPY", 1000m, 1, "USD", 6.50m),
                new CategoryTotal(ExpenseCategory.Meals, "USD", 10m, 1, "USD", 10m),
            ],
            totals);
        Assert.Equal(38.50m, totals.Sum(t => t.BaseTotal));
    }

    [Fact]
    public async Task The_base_currency_rate_is_fixed_and_bad_rates_are_refused()
    {
        var approver = await app.ClientForAsync(await app.CreateUserAsync(UserRole.Approver));

        await (await approver.PutAsJsonAsync("/api/exchange-rates/USD", new { rateToBase = 2m }, Ct))
            .ShouldBeProblemAsync(HttpStatusCode.BadRequest, "rate.base_fixed");
        await (await approver.PutAsJsonAsync("/api/exchange-rates/EUR", new { rateToBase = 0m }, Ct))
            .ShouldBeProblemAsync(HttpStatusCode.BadRequest, "rate.out_of_range");
        await (await approver.PutAsJsonAsync("/api/exchange-rates/XYZ", new { rateToBase = 1m }, Ct))
            .ShouldBeProblemAsync(HttpStatusCode.NotFound, "rate.not_found");
    }

    [Fact]
    public async Task Employees_cannot_change_rates()
    {
        var employee = await app.ClientForAsync(await app.CreateUserAsync());

        var response = await employee.PutAsJsonAsync("/api/exchange-rates/EUR", new { rateToBase = 5m }, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
