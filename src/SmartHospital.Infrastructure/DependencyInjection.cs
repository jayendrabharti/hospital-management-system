using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SmartHospital.Application.Common;
using SmartHospital.Infrastructure.Data;
using SmartHospital.Infrastructure.Identity;
using SmartHospital.Infrastructure.Seeding;
using SmartHospital.Infrastructure.Services;

namespace SmartHospital.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // Read the connection string when the context is built so tests can override it.
        services.AddDbContextFactory<AppDbContext>((provider, options) => options.UseNpgsql(
            provider.GetRequiredService<IConfiguration>().GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.")));

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IAppDbContextFactory, AppDbContextFactory>();
        services.AddSingleton<IDbErrorClassifier, PostgresErrorClassifier>();
        services.AddSingleton<IRealtimeBus, InProcessRealtimeBus>();
        services.AddSingleton<IAppEmailSender, LoggingEmailSender>();
        services.AddSingleton<IUserAccountService, UserAccountService>();
        services.AddScoped<DbInitializer>();
        services.AddScoped<DemoSeeder>();

        if (configuration.GetValue("Jobs:Forecasting", true)) services.AddHostedService<ForecastJob>();
        if (configuration.GetValue("Jobs:Reminders", true)) services.AddHostedService<ReminderJob>();
        return services;
    }
}
