using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Tally.Domain;
using Tally.Web.Application;
using Tally.Web.Infrastructure.Auth;

namespace Tally.Web.Api;

public static class ReceiptEndpoints
{
    // Room for the multipart boundaries and headers around the largest allowed file.
    private const long MaxRequestBytes = Receipt.MaxSizeBytes + (64 * 1024);

    public static RouteGroupBuilder MapReceiptEndpoints(this RouteGroupBuilder api)
    {
        var receipts = api.MapGroup("/claims/{id:guid}/receipt").WithTags("Receipts");

        // The API takes bearer tokens only, which a browser never sends on its own, so there is
        // no cross-site form post to defend against with an antiforgery token.
        receipts.MapPost("/", Attach)
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes))
            .WithSummary("Attach a receipt (PDF, PNG or JPEG, up to 5 MB) to my own pending claim, as multipart form field 'file'");

        receipts.MapGet("/", Download).WithSummary("Download a claim's receipt");

        return api;
    }

    private static async Task<Results<Created<ReceiptResponse>, ProblemHttpResult>> Attach(
        Guid id, IFormFile file, ClaimsPrincipal principal, ReceiptService receipts, CancellationToken ct)
    {
        await using var content = file.OpenReadStream();
        var result = await receipts.AttachAsync(principal.ToCurrentUser(), id, file.FileName, file.ContentType, file.Length, content, ct);
        return result.IsSuccess
            ? TypedResults.Created($"/api/claims/{id}/receipt", result.Value)
            : result.Error!.ToProblem();
    }

    private static async Task<Results<FileStreamHttpResult, ProblemHttpResult>> Download(
        Guid id, ClaimsPrincipal principal, ReceiptService receipts, HttpContext http, CancellationToken ct)
    {
        var result = await receipts.OpenAsync(principal.ToCurrentUser(), id, ct);
        if (!result.IsSuccess)
        {
            return result.Error!.ToProblem();
        }

        // Served as a download, and never sniffed into something the browser would run.
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return TypedResults.Stream(result.Value.Content, result.Value.ContentType, result.Value.FileName);
    }
}
