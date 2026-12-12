namespace Tally.Web.Application;

public sealed class ReportingOptions
{
    public const string Section = "Reporting";

    /// <summary>The currency report totals are converted into. The seeded rates assume USD.</summary>
    public string BaseCurrency { get; set; } = "USD";
}
