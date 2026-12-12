namespace Tally.Web.Application;

public sealed class ReportingOptions
{
    public const string Section = "Reporting";

    /// <summary>
    /// The currency report totals are converted into. The seeded rates are in USD; a rate whose
    /// base doesn't match this is treated as missing until it is set again.
    /// </summary>
    public string BaseCurrency { get; set; } = "USD";
}
