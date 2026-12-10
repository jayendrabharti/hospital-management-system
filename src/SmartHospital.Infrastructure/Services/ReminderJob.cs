using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SmartHospital.Application.Appointments;

namespace SmartHospital.Infrastructure.Services;

/// <summary>
/// Every few minutes: sends day-before appointment reminders and closes waitlist entries whose dates
/// have passed. Each step is safe to repeat, so a missed or doubled run does no harm.
/// </summary>
public class ReminderJob(IServiceScopeFactory scopes, ILogger<ReminderJob> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
            using var timer = new PeriodicTimer(Interval);
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ReminderService>().SendDueAsync(cancellationToken);
            var expired = await scope.ServiceProvider.GetRequiredService<WaitlistService>().ExpireStaleAsync(cancellationToken);
            if (expired > 0) logger.LogInformation("Closed {Count} expired waitlist entries", expired);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Reminder run failed; it will be retried");
        }
    }
}
