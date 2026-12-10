using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using SmartHospital.Domain.Appointments;
using SmartHospital.Domain.Inventory;
using SmartHospital.Domain.Network;
using SmartHospital.Domain.Operations;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Common;

public interface IAppDbContext : IAsyncDisposable
{
    DbSet<Hospital> Hospitals { get; }
    DbSet<Department> Departments { get; }
    DbSet<Doctor> Doctors { get; }
    DbSet<DoctorAffiliation> Affiliations { get; }
    DbSet<Patient> Patients { get; }
    DbSet<StaffMembership> StaffMemberships { get; }
    DbSet<ScheduleTemplate> ScheduleTemplates { get; }
    DbSet<ScheduleException> ScheduleExceptions { get; }
    DbSet<Appointment> Appointments { get; }
    DbSet<AppointmentStatusHistory> AppointmentHistory { get; }
    DbSet<Rating> Ratings { get; }
    DbSet<WaitlistEntry> WaitlistEntries { get; }
    DbSet<InventoryItem> InventoryItems { get; }
    DbSet<StockLocation> StockLocations { get; }
    DbSet<StockBatch> StockBatches { get; }
    DbSet<StockMovement> StockMovements { get; }
    DbSet<DepartmentItemPolicy> ItemPolicies { get; }
    DbSet<AllocationRequest> AllocationRequests { get; }
    DbSet<ForecastResult> Forecasts { get; }
    DbSet<InventoryAlert> InventoryAlerts { get; }
    DbSet<InsightDigest> InsightDigests { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<AuditLog> AuditLogs { get; }

    DatabaseFacade Database { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Services create one short-lived context per operation; Blazor circuits live too long to share one.</summary>
public interface IAppDbContextFactory
{
    Task<IAppDbContext> CreateAsync(CancellationToken cancellationToken = default);
}

public interface IDbErrorClassifier
{
    bool IsUniqueViolation(Exception exception);
}

public sealed record UserIdentity(string UserId, string DisplayName, string Email, IReadOnlyCollection<string> Roles)
{
    public bool IsInRole(string role) => Roles.Contains(role);
}

public interface ICurrentUser
{
    /// <summary>Null for anonymous visitors.</summary>
    Task<UserIdentity?> GetAsync();
}

public sealed record ProvisionedAccount(string UserId, bool Created, string? TemporaryPassword);

public interface IUserAccountService
{
    /// <summary>Creates an account with the chosen password. Fails when the email is already registered.</summary>
    Task<Result<string>> CreateAsync(string email, string fullName, string password, string role);

    /// <summary>
    /// Finds the account for this email or creates one with a one-time password, then grants the role.
    /// An existing account's password is never changed.
    /// </summary>
    Task<Result<ProvisionedAccount>> ProvisionAsync(string email, string fullName, string role);

    Task RemoveRoleAsync(string userId, string role);
    Task<IReadOnlyList<string>> UserIdsInRoleAsync(string role);
}

public interface IAppEmailSender
{
    Task SendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default);
}

public enum RealtimeEventType
{
    AppointmentChanged,
    SlotAvailabilityChanged,
    QueueChanged,
    StockChanged,
    AlertRaised,
    AllocationRequestChanged,
    NotificationReceived,
    WaitlistChanged,
}

public sealed record RealtimeEvent(RealtimeEventType Type, int? EntityId = null);

public interface IRealtimeBus
{
    IDisposable Subscribe(string topic, Func<RealtimeEvent, Task> handler);
    void Publish(string topic, RealtimeEvent realtimeEvent);
}

public static class Topics
{
    public static string Hospital(int id) => $"hospital:{id}";
    public static string Department(int id) => $"dept:{id}";
    public static string Doctor(int id) => $"doctor:{id}";
    public static string User(string id) => $"user:{id}";
}
