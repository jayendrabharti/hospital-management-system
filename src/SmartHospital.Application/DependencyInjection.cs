using Microsoft.Extensions.DependencyInjection;
using SmartHospital.Application.Ai;
using SmartHospital.Application.Appointments;
using SmartHospital.Application.Common;
using SmartHospital.Application.Discovery;
using SmartHospital.Application.Inventory;
using SmartHospital.Application.Network;
using SmartHospital.Application.Notifications;
using SmartHospital.Application.Scheduling;

namespace SmartHospital.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<AccessGuard>();
        services.AddScoped<AuditService>();
        services.AddScoped<AuditQueryService>();
        services.AddScoped<Notifier>();
        services.AddScoped<InboxService>();

        services.AddScoped<HospitalService>();
        services.AddScoped<OrganisationService>();
        services.AddScoped<DiscoveryService>();

        services.AddScoped<AvailabilityService>();
        services.AddScoped<ScheduleService>();

        services.AddScoped<AppointmentEvents>();
        services.AddScoped<BookingService>();
        services.AddScoped<QueueService>();
        services.AddScoped<PatientService>();
        services.AddScoped<RatingService>();
        services.AddScoped<WaitlistService>();
        services.AddScoped<ReminderService>();

        services.AddScoped<CatalogService>();
        services.AddScoped<StockLedger>();
        services.AddScoped<StockMonitor>();
        services.AddScoped<StockService>();
        services.AddScoped<PolicyService>();
        services.AddScoped<AllocationService>();
        services.AddScoped<AlertService>();

        services.AddScoped<RecommendationService>();
        services.AddScoped<ForecastService>();
        services.AddScoped<InsightsService>();
        return services;
    }
}
