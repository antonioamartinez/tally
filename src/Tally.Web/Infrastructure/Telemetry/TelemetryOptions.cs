namespace Tally.Web.Infrastructure.Telemetry;

public enum TelemetryExporter
{
    /// <summary>Collect nothing outside the process. The default, so a plain run needs no collector.</summary>
    None,

    /// <summary>Write spans and metrics to standard output.</summary>
    Console,

    /// <summary>Send spans, metrics and logs over OTLP. The endpoint comes from <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>.</summary>
    Otlp,
}

public sealed class TelemetryOptions
{
    public const string Section = "Telemetry";

    public TelemetryExporter Exporter { get; set; } = TelemetryExporter.None;
}
