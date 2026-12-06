using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SmartHospital.Application.Ai;
using SmartHospital.Infrastructure.Data;

namespace SmartHospital.Infrastructure.Services;

/// <summary>Refreshes forecasts and alerts once a day, catching up at start-up if today's run is missing.</summary>
public class ForecastJob(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ForecastJob> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            using var timer = new PeriodicTimer(Interval);
            do
            {
                await RunIfStaleAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private async Task RunIfStaleAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var startOfDay = clock.GetUtcNow().UtcDateTime.Date;
            if (await db.Forecasts.AnyAsync(f => f.GeneratedAtUtc >= startOfDay, cancellationToken)) return;

            logger.LogInformation("Running the daily forecast");
            await scope.ServiceProvider.GetRequiredService<ForecastService>().RunAllAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The daily forecast failed; it will be retried");
        }
    }
}
