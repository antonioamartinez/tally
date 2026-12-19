using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Tally.Web.Application;
using Tally.Web.Infrastructure.Auth;

namespace Tally.Web.Api;

public static class AuthEndpoints
{
    /// <summary>Per-client limit shared by sign-in and registration.</summary>
    public const string AuthRateLimit = "auth";

    /// <summary>Per-client limit for refreshing tokens, kept apart from sign-in so refreshes can't use up the login budget.</summary>
    public const string RefreshRateLimit = "auth-refresh";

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
            .WithSummary("Exchange email and password for a short-lived bearer token and a refresh token");

        auth.MapPost("/refresh", Refresh)
            .AllowAnonymous()
            .RequireRateLimiting(RefreshRateLimit)
            .WithSummary("Exchange a refresh token for a new bearer token and refresh token. Each refresh token works once; using one twice revokes every token from that sign-in.");

        auth.MapPost("/sign-out", SignOut)
            .AllowAnonymous()
            .RequireRateLimiting(RefreshRateLimit)
            .WithSummary("Sign out by revoking the refresh token and every other token from the same sign-in. Answers 204 whether or not the token was known. Access tokens already issued stay valid until they expire.");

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
        LoginRequest request, AuthService auth, TokenService tokens, CancellationToken ct)
    {
        var result = await auth.VerifyCredentialsAsync(request.Email, request.Password, ct);
        if (!result.IsSuccess)
        {
            return result.Error!.ToProblem();
        }

        return TypedResults.Ok(await tokens.IssueAsync(result.Value, ct));
    }

    private static async Task<Results<Ok<TokenResponse>, ProblemHttpResult>> Refresh(
        RefreshRequest request, TokenService tokens, CancellationToken ct)
    {
        var result = await tokens.RefreshAsync(request.RefreshToken, ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.Error!.ToProblem();
    }

    private static async Task<NoContent> SignOut(RefreshRequest request, TokenService tokens, CancellationToken ct)
    {
        await tokens.SignOutAsync(request.RefreshToken, ct);
        return TypedResults.NoContent();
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
