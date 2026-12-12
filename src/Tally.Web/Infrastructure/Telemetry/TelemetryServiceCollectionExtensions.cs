using System.Reflection;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Tally.Web.Infrastructure.Telemetry;

public static class TelemetryServiceCollectionExtensions
{
    public static IServiceCollection AddTallyTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(TelemetryOptions.Section).Get<TelemetryOptions>() ?? new TelemetryOptions();
        var version = typeof(TallyTelemetry).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        services.AddSingleton<TallyMetrics>();

        var telemetry = services.AddOpenTelemetry();
        telemetry
            .ConfigureResource(r => r.AddService(TallyTelemetry.ServiceName, serviceVersion: version))
            .WithTracing(tracing =>
            {
                tracing
                    .AddSource(TallyTelemetry.SourceName)
                    // Load balancers poll /health every few seconds; those traces would drown the real ones.
                    .AddAspNetCoreInstrumentation(o => o.Filter = http => !http.Request.Path.StartsWithSegments("/health"))
                    // Records SQL text with placeholders. Parameter values (descriptions, notes) are left
                    // out by default; TelemetryTests checks that a review note never reaches a span.
                    .AddEntityFrameworkCoreInstrumentation();

                _ = options.Exporter switch
                {
                    TelemetryExporter.Console => tracing.AddConsoleExporter(),
                    TelemetryExporter.Otlp => tracing.AddOtlpExporter(),
                    _ => tracing,
                };
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddMeter(TallyMetrics.MeterName)
                    .AddAspNetCoreInstrumentation();

                _ = options.Exporter switch
                {
                    TelemetryExporter.Console => metrics.AddConsoleExporter(),
                    TelemetryExporter.Otlp => metrics.AddOtlpExporter(),
                    _ => metrics,
                };
            });

        // Logs already go to the console. Over OTLP they also reach the backend, carrying the
        // trace and span ids of the request that wrote them, so a trace links to its logs. The
        // formatted message is sent as well; otherwise the backend shows only the template.
        if (options.Exporter == TelemetryExporter.Otlp)
        {
            telemetry.WithLogging(logging => logging.AddOtlpExporter(), o => o.IncludeFormattedMessage = true);
        }

        return services;
    }
}
