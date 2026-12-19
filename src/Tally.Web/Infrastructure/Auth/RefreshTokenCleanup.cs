using Tally.Web.Application;

namespace Tally.Web.Infrastructure.Auth;

/// <summary>
/// Deletes expired and revoked refresh token rows at startup and then once an hour. Every
/// instance runs it; the delete is the same statement each time, so instances running it
/// together do no harm.
/// </summary>
public sealed partial class RefreshTokenCleanup(
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<RefreshTokenCleanup> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var deleted = await scope.ServiceProvider.GetRequiredService<TokenService>().DeleteStaleAsync(stoppingToken);
                LogDeleted(logger, deleted);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // A failed run is retried on the next tick rather than stopping the app.
                LogFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} expired or revoked refresh tokens")]
    private static partial void LogDeleted(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refresh token cleanup failed; trying again on the next run")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
