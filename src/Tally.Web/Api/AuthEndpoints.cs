using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Tally.Web.Application;
using Tally.Web.Infrastructure.Auth;

namespace Tally.Web.Api;

public static class AuthEndpoints
{
    /// <summary>Per-client limit shared by sign-in and registration.</summary>
    public const string AuthRateLimit = "auth";

    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Auth");

        auth.MapPost("/register", Register)
            .AllowAnonymous()
            .RequireRateLimiting(AuthRateLimit)
            .WithSummary("Create an employee account. The response is the same whether or not the email is taken.");

        auth.MapPost("/token", IssueToken)
            .AllowAnonymous()
            .RequireRateLimiting(AuthRateLimit)
            .WithSummary("Exchange email and password for a bearer token");

        auth.MapGet("/me", Me)
            .WithSummary("The signed-in user");

        return api;
    }

    private static async Task<Ok<RegisterResponse>> Register(
        RegisterRequest request, AuthService auth, CancellationToken ct)
    {
        await auth.RegisterAsync(request, ct);

        // Same status and body for a new and an existing email, so this endpoint can't be used
        // to find out who has an account.
        return TypedResults.Ok(new RegisterResponse("If that email was free, the account is ready. Sign in to continue."));
    }

    private static async Task<Results<Ok<TokenResponse>, ProblemHttpResult>> IssueToken(
        LoginRequest request, AuthService auth, TokenIssuer tokens, CancellationToken ct)
    {
        var result = await auth.VerifyCredentialsAsync(request.Email, request.Password, ct);
        if (!result.IsSuccess)
        {
            return result.Error!.ToProblem();
        }

        var token = tokens.Issue(result.Value);
        return TypedResults.Ok(new TokenResponse(token.Token, token.ExpiresAtUtc));
    }

    private static async Task<Results<Ok<UserResponse>, NotFound>> Me(
        ClaimsPrincipal principal, AuthService auth, CancellationToken ct)
    {
        var user = await auth.FindAsync(principal.ToCurrentUser().Id, ct);
        return user is null
            ? TypedResults.NotFound()
            : TypedResults.Ok(new UserResponse(user.Id, user.Email, user.DisplayName, user.Role));
    }
}
