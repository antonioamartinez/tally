using System.Reflection;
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

        services.AddOpenTelemetry()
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

        return services;
    }
}
