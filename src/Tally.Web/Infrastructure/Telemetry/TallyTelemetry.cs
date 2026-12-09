using System.Diagnostics;
using Tally.Domain;

namespace Tally.Web.Infrastructure.Telemetry;

/// <summary>
/// The app's own trace source. Request and database spans come from the ASP.NET Core and
/// EF Core instrumentation; spans from this source sit between them and name the use case.
/// </summary>
public static class TallyTelemetry
{
    public const string ServiceName = "tally";
    public const string SourceName = "Tally";

    public static readonly ActivitySource ActivitySource = new(SourceName);

    /// <summary>Tags the span with the domain error code, so a trace shows why a use case failed.</summary>
    public static Error RecordError(this Activity? activity, Error error)
    {
        if (activity is not null)
        {
            activity.SetTag("error.type", error.Code);
            activity.SetTag(TallyTags.ErrorCode, error.Code);
            activity.SetStatus(ActivityStatusCode.Error, error.Code);
        }

        return error;
    }

    /// <summary>
    /// For an exception filter: records an unexpected exception on the span while it is still
    /// open, and returns false so the exception keeps propagating with its stack intact.
    /// </summary>
    public static bool RecordException(this Activity? activity, Exception exception)
    {
        if (activity is not null)
        {
            var type = exception.GetType().FullName;
            activity.SetTag("error.type", type);
            activity.SetStatus(ActivityStatusCode.Error, type);
            activity.AddException(exception);
        }

        return false;
    }
}

/// <summary>Attribute names for spans and metrics. Values are kept low-cardinality on metrics.</summary>
public static class TallyTags
{
    public const string ClaimId = "tally.claim.id";
    public const string Category = "tally.claim.category";
    public const string Outcome = "tally.claim.outcome";
    public const string Operation = "tally.claim.operation";
    public const string ErrorCode = "tally.error.code";
}
