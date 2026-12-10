using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Tally.IntegrationTests;

/// <summary>
/// Runs the app with the OTLP exporter set up the way Grafana Cloud's OTLP gateway wants it:
/// http/protobuf, a base endpoint ending in /otlp and a Basic auth header written with %20, and
/// checks what actually goes over the wire to a local stand-in for the gateway.
/// </summary>
public sealed class OtlpExportTests
{
    [Fact]
    public async Task Otlp_exporter_sends_traces_metrics_and_logs_with_the_configured_auth_header()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = OtlpGateway.Start();
        await using var factory = new TallyAppFactory();

        await using (var app = factory.WithWebHostBuilder(b => b
            .UseSetting("Telemetry:Exporter", "Otlp")
            .UseSetting("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf")
            .UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", gateway.BaseAddress + "otlp")
            .UseSetting("OTEL_EXPORTER_OTLP_HEADERS", "Authorization=Basic%20MTIzNDU6dGVzdC10b2tlbg==")))
        {
            var response = await app.CreateClient().GetAsync("/Account/Login", ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            app.Services.GetRequiredService<ILoggerFactory>()
                .CreateLogger("Tally.IntegrationTests")
                .LogWarning("OTLP log export check");
        }

        // Disposing the app shuts the providers down, which flushes every pending batch. The host
        // finishes disposing on its own thread after DisposeAsync returns, so wait for the exports.
        string[] signals = ["/otlp/v1/traces", "/otlp/v1/metrics", "/otlp/v1/logs"];
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && !signals.All(p => gateway.Requests.Any(r => r.Path == p)))
        {
            await Task.Delay(50, ct);
        }

        var requests = gateway.Requests.ToList();
        foreach (var signal in signals)
        {
            Assert.Contains(requests, r => r.Path == signal);
        }

        // %20 is decoded to a space, as the OTLP spec requires, and base64 characters pass through.
        Assert.All(requests, r => Assert.Equal("Basic MTIzNDU6dGVzdC10b2tlbg==", r.Authorization));
    }

    private sealed record ReceivedRequest(string Path, string? Authorization);

    /// <summary>Accepts every OTLP/HTTP export and remembers its path and auth header.</summary>
    private sealed class OtlpGateway : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;

        private OtlpGateway(int port)
        {
            BaseAddress = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(BaseAddress);
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public string BaseAddress { get; }

        public ConcurrentQueue<ReceivedRequest> Requests { get; } = new();

        public static OtlpGateway Start()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return new OtlpGateway(port);
        }

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                await context.Request.InputStream.CopyToAsync(Stream.Null);
                Requests.Enqueue(new ReceivedRequest(context.Request.Url!.AbsolutePath, context.Request.Headers["Authorization"]));
                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/x-protobuf";
                context.Response.Close();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            _listener.Close();
            await _loop;
        }
    }
}
