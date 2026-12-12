using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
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
    public async Task After_the_base_currency_changes_rates_set_against_the_old_base_count_as_missing()
    {
        await using var database = new TallyAppFactory();
        using var euroBased = database.WithWebHostBuilder(b => b.UseSetting("Reporting:BaseCurrency", "EUR"));
        var employee = await SignedIn(euroBased, await database.CreateUserAsync());
        var approver = await SignedIn(euroBased, await database.CreateUserAsync(UserRole.Approver));

        var created = await employee.PostAsJsonAsync(
            "/api/claims", new { description = "Taxi", category = "Travel", amount = 10m, currency = "USD", incurredOn = Today }, Ct);
        var claim = await created.ReadAsync<ClaimResponse>(HttpStatusCode.Created);
        await (await approver.PostAsJsonAsync($"/api/claims/{claim.Id}/approve", new { }, Ct)).ShouldHaveStatusAsync(HttpStatusCode.OK);
        var url = $"/api/reports/approved-totals?from={Today.AddDays(-1):yyyy-MM-dd}&to={Today:yyyy-MM-dd}";

        // The seeded USD rate is 1 USD per USD, not a rate into EUR.
        await (await approver.GetAsync(url, Ct)).ShouldBeProblemAsync(HttpStatusCode.Conflict, "report.rate_missing");

        var updated = await (await approver.PutAsJsonAsync("/api/exchange-rates/USD", new { rateToBase = 0.92m }, Ct))
            .ReadAsync<ExchangeRateResponse>(HttpStatusCode.OK);
        Assert.Equal("EUR", updated.BaseCurrency);

        var totals = await (await approver.GetAsync(url, Ct)).ReadAsync<List<CategoryTotal>>(HttpStatusCode.OK);
        Assert.Equal([new CategoryTotal(ExpenseCategory.Travel, "USD", 10m, 1, "EUR", 9.20m)], totals);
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

    private async Task<HttpClient> SignedIn(WebApplicationFactory<Program> host, TestUser user)
    {
        var client = host.CreateClient();
        var tokens = await (await client.PostAsJsonAsync("/api/auth/token", new { user.Email, Password = TallyAppFactory.Password }, Ct))
            .ReadAsync<TokenResponse>(HttpStatusCode.OK);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return client;
    }
}
