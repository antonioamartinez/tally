using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Tally.Web.Application;
using Tally.Web.Infrastructure.Auth;

namespace Tally.Web.Api;

public static class ExchangeRateEndpoints
{
    public static RouteGroupBuilder MapExchangeRateEndpoints(this RouteGroupBuilder api)
    {
        var rates = api.MapGroup("/exchange-rates")
            .RequireAuthorization(Policies.Approver)
            .WithTags("Reports");

        rates.MapGet("/", List).WithSummary("The rate from each supported currency into the base currency");
        rates.MapPut("/{currency}", Update).WithSummary("Set how many units of the base currency one unit of a currency is worth");

        return api;
    }

    private static Task<IReadOnlyList<ExchangeRateResponse>> List(ExchangeRateService rates, CancellationToken ct) =>
        rates.ListAsync(ct);

    private static async Task<Results<Ok<ExchangeRateResponse>, ProblemHttpResult>> Update(
        string currency, UpdateExchangeRateRequest request, ClaimsPrincipal principal, ExchangeRateService rates, CancellationToken ct)
    {
        var result = await rates.UpdateAsync(principal.ToCurrentUser(), currency, request.RateToBase!.Value, ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.Error!.ToProblem();
    }
}
