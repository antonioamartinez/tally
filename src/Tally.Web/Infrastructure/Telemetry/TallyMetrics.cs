using System.Diagnostics.Metrics;
using Tally.Domain;

namespace Tally.Web.Infrastructure.Telemetry;

/// <summary>Business metrics for the claim workflow, on the <c>Tally</c> meter.</summary>
public sealed class TallyMetrics
{
    public const string MeterName = "Tally";

    // Reviews take minutes to weeks, so the default buckets (tuned for milliseconds) would put
    // every decision in the last bucket.
    private static readonly double[] ReviewBuckets =
        [60, 300, 900, 3_600, 4 * 3_600, 86_400, 3 * 86_400, 7 * 86_400, 30 * 86_400];

    private readonly Counter<long> _submitted;
    private readonly Counter<long> _decided;
    private readonly Counter<long> _concurrentUpdates;
    private readonly Histogram<double> _reviewDuration;

    public TallyMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _submitted = meter.CreateCounter<long>(
            "tally.claims.submitted", "{claim}", "Expense claims submitted.");
        _decided = meter.CreateCounter<long>(
            "tally.claims.decided", "{claim}", "Claims approved, rejected or withdrawn.");
        _concurrentUpdates = meter.CreateCounter<long>(
            "tally.claims.concurrent_updates", "{claim}",
            "Changes refused because another request changed the claim first.");
        _reviewDuration = meter.CreateHistogram(
            "tally.claims.review.duration", "s",
            "Time from submission to an approve or reject decision.",
            tags: null,
            advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = ReviewBuckets });
    }

    public void Submitted(ExpenseClaim claim) =>
        _submitted.Add(1, new KeyValuePair<string, object?>(TallyTags.Category, claim.Category.ToString()));

    public void Decided(ExpenseClaim claim, string outcome)
    {
        var tag = new KeyValuePair<string, object?>(TallyTags.Outcome, outcome);
        _decided.Add(1, tag);

        // Withdrawals aren't reviews, so they have no reviewed time and stay out of the histogram.
        if (claim.ReviewedAtUtc is { } reviewedAt)
        {
            _reviewDuration.Record((reviewedAt - claim.SubmittedAtUtc).TotalSeconds, tag);
        }
    }

    public void ConcurrentUpdate(string operation) =>
        _concurrentUpdates.Add(1, new KeyValuePair<string, object?>(TallyTags.Operation, operation));
}
