using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql;
using SmartHospital.Application.Common;
using SmartHospital.Domain.Appointments;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;
using SmartHospital.Domain.Network;
using SmartHospital.Domain.Operations;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Infrastructure.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<ApplicationUser>(options), IAppDbContext
{
    public DbSet<Hospital> Hospitals => Set<Hospital>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Doctor> Doctors => Set<Doctor>();
    public DbSet<DoctorAffiliation> Affiliations => Set<DoctorAffiliation>();
    public DbSet<Patient> Patients => Set<Patient>();
    public DbSet<StaffMembership> StaffMemberships => Set<StaffMembership>();
    public DbSet<ScheduleTemplate> ScheduleTemplates => Set<ScheduleTemplate>();
    public DbSet<ScheduleException> ScheduleExceptions => Set<ScheduleException>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<AppointmentStatusHistory> AppointmentHistory => Set<AppointmentStatusHistory>();
    public DbSet<Rating> Ratings => Set<Rating>();
    public DbSet<WaitlistEntry> WaitlistEntries => Set<WaitlistEntry>();
    public DbSet<InventoryItem> InventoryItems => Set<InventoryItem>();
    public DbSet<StockLocation> StockLocations => Set<StockLocation>();
    public DbSet<StockBatch> StockBatches => Set<StockBatch>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<DepartmentItemPolicy> ItemPolicies => Set<DepartmentItemPolicy>();
    public DbSet<AllocationRequest> AllocationRequests => Set<AllocationRequest>();
    public DbSet<ForecastResult> Forecasts => Set<ForecastResult>();
    public DbSet<InventoryAlert> InventoryAlerts => Set<InventoryAlert>();
    public DbSet<InsightDigest> InsightDigests => Set<InsightDigest>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        // Every stored instant is UTC; PostgreSQL (timestamptz) refuses anything not marked as such.
        builder.Properties<DateTime>().HaveConversion<UtcConverter>();
        builder.Properties<DateTime?>().HaveConversion<NullableUtcConverter>();
        builder.Properties<decimal>().HavePrecision(18, 2);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<ApplicationUser>().Property(u => u.FullName).HasMaxLength(120);

        builder.Entity<Hospital>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(150);
            e.Property(x => x.Address).HasMaxLength(250);
            e.Property(x => x.City).HasMaxLength(80);
            e.Property(x => x.Phone).HasMaxLength(30);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.TimeZoneId).HasMaxLength(80);
            e.HasIndex(x => new { x.Name, x.City }).IsUnique();
            e.HasIndex(x => x.Status);
        });
        builder.Entity<Department>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Specialty).HasMaxLength(100);
            e.HasIndex(x => new { x.HospitalId, x.Name }).IsUnique();
        });
        builder.Entity<Doctor>(e =>
        {
            e.Property(x => x.UserId).HasMaxLength(450);
            e.Property(x => x.FullName).HasMaxLength(120);
            e.Property(x => x.Email).HasMaxLength(200);
            e.Property(x => x.Specialization).HasMaxLength(100);
            e.Property(x => x.Qualifications).HasMaxLength(200);
            e.Property(x => x.Bio).HasMaxLength(1500);
            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => x.UserId).IsUnique().HasFilter("\"UserId\" IS NOT NULL");
        });
        builder.Entity<DoctorAffiliation>(e =>
            e.HasIndex(x => new { x.DoctorId, x.DepartmentId }).IsUnique());
        builder.Entity<Patient>(e =>
        {
            e.Property(x => x.UserId).HasMaxLength(450);
            e.Property(x => x.FullName).HasMaxLength(120);
            e.Property(x => x.Phone).HasMaxLength(30);
            e.Property(x => x.Email).HasMaxLength(200);
            e.HasIndex(x => x.UserId).IsUnique().HasFilter("\"UserId\" IS NOT NULL");
            e.HasIndex(x => x.Phone);
        });
        builder.Entity<StaffMembership>(e =>
        {
            e.Property(x => x.UserId).HasMaxLength(450);
            e.Property(x => x.Role).HasMaxLength(30);
            e.Property(x => x.FullName).HasMaxLength(120);
            e.Property(x => x.Email).HasMaxLength(200);
            e.HasIndex(x => new { x.UserId, x.HospitalId, x.Role }).IsUnique();
        });
        builder.Entity<ScheduleException>(e =>
        {
            e.Property(x => x.Reason).HasMaxLength(300);
            e.HasIndex(x => new { x.AffiliationId, x.Date });
        });

        builder.Entity<Appointment>(e =>
        {
            e.Property(x => x.Reason).HasMaxLength(500);
            e.Property(x => x.BookedByUserId).HasMaxLength(450);
            e.Property(x => x.RowVersion).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            // The database itself refuses a double booking.
            e.HasIndex(x => new { x.AffiliationId, x.StartUtc, x.SeatNo }).IsUnique().HasFilter("\"IsActive\"");
            e.HasIndex(x => new { x.PatientId, x.StartUtc }).IsUnique().HasFilter("\"IsActive\"");
            e.HasIndex(x => x.StartUtc);
            e.HasIndex(x => new { x.Status, x.ReminderSentAtUtc, x.StartUtc });
            e.HasOne(x => x.Rating).WithOne(r => r.Appointment).HasForeignKey<Rating>(r => r.AppointmentId);
        });
        builder.Entity<AppointmentStatusHistory>(e =>
        {
            e.Property(x => x.ChangedByUserId).HasMaxLength(450);
            e.Property(x => x.Note).HasMaxLength(500);
        });
        builder.Entity<Rating>(e =>
        {
            e.Property(x => x.Comment).HasMaxLength(1000);
            e.HasIndex(x => x.AppointmentId).IsUnique();
            e.HasIndex(x => x.DoctorId);
            e.HasIndex(x => x.HospitalId);
        });

        builder.Entity<WaitlistEntry>(e =>
        {
            // One open entry per patient and doctor-at-hospital; joining again updates the dates.
            e.HasIndex(x => new { x.PatientId, x.AffiliationId }).IsUnique()
                .HasFilter($"\"Status\" = {(int)WaitlistStatus.Waiting}");
            e.HasIndex(x => new { x.AffiliationId, x.Status, x.CreatedAtUtc });
        });

        builder.Entity<InventoryItem>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(150);
            e.Property(x => x.GenericName).HasMaxLength(150);
            e.Property(x => x.Unit).HasMaxLength(30);
            e.Property(x => x.Strength).HasMaxLength(50);
        });
        builder.Entity<StockLocation>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => x.DepartmentId).IsUnique().HasFilter("\"DepartmentId\" IS NOT NULL");
        });
        builder.Entity<StockBatch>(e =>
        {
            e.Property(x => x.BatchNo).HasMaxLength(50);
            e.Property(x => x.RowVersion).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            e.HasIndex(x => new { x.LocationId, x.ItemId, x.BatchNo }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("CK_StockBatches_Quantity", "\"QuantityOnHand\" >= 0"));
        });
        builder.Entity<StockMovement>(e =>
        {
            e.Property(x => x.UserId).HasMaxLength(450);
            e.Property(x => x.Note).HasMaxLength(300);
            e.HasIndex(x => new { x.HospitalId, x.Type, x.AtUtc });
            e.HasOne(x => x.FromLocation).WithMany().HasForeignKey(x => x.FromLocationId);
            e.HasOne(x => x.ToLocation).WithMany().HasForeignKey(x => x.ToLocationId);
        });
        builder.Entity<DepartmentItemPolicy>(e =>
            e.HasIndex(x => new { x.DepartmentId, x.ItemId }).IsUnique());
        builder.Entity<AllocationRequest>(e =>
        {
            e.Property(x => x.Reason).HasMaxLength(300);
            e.Property(x => x.ReviewNote).HasMaxLength(300);
            e.HasIndex(x => new { x.HospitalId, x.Status });
            e.HasIndex(x => new { x.DepartmentId, x.ItemId }).IsUnique()
                .HasFilter($"\"Status\" = {(int)AllocationStatus.Suggested} AND \"Source\" = {(int)AllocationSource.System}");
        });

        builder.Entity<ForecastResult>(e =>
        {
            e.Property(x => x.SeriesKey).HasMaxLength(80);
            e.HasIndex(x => new { x.SeriesKey, x.Date }).IsUnique();
            e.HasIndex(x => new { x.HospitalId, x.Date });
        });
        builder.Entity<InventoryAlert>(e =>
        {
            e.Property(x => x.Message).HasMaxLength(500);
            e.HasIndex(x => new { x.LocationId, x.ItemId, x.Type, x.BatchId }).IsUnique()
                .HasFilter($"\"Status\" <> {(int)AlertStatus.Resolved}");
            e.HasIndex(x => new { x.HospitalId, x.Status });
        });
        builder.Entity<InsightDigest>(e =>
        {
            e.Property(x => x.Model).HasMaxLength(80);
            e.HasIndex(x => new { x.HospitalId, x.GeneratedAtUtc });
        });
        builder.Entity<Notification>(e =>
        {
            e.Property(x => x.UserId).HasMaxLength(450);
            e.Property(x => x.Title).HasMaxLength(150);
            e.Property(x => x.Body).HasMaxLength(1000);
            e.Property(x => x.Link).HasMaxLength(300);
            e.HasIndex(x => new { x.UserId, x.IsRead });
        });
        builder.Entity<AuditLog>(e =>
        {
            e.Property(x => x.UserId).HasMaxLength(450);
            e.Property(x => x.UserName).HasMaxLength(120);
            e.Property(x => x.Action).HasMaxLength(100);
            e.Property(x => x.EntityType).HasMaxLength(60);
            e.Property(x => x.Details).HasMaxLength(1000);
            e.HasIndex(x => new { x.HospitalId, x.AtUtc });
        });

        // Operational records are never removed as a side effect of deleting something else.
        // Only a record's own children (history, weekly sessions, exceptions) go with it.
        foreach (var key in builder.Model.GetEntityTypes()
                     .Where(t => typeof(Entity).IsAssignableFrom(t.ClrType))
                     .SelectMany(t => t.GetForeignKeys()))
        {
            var owned = key.DeclaringEntityType.ClrType;
            key.DeleteBehavior = owned == typeof(AppointmentStatusHistory) || owned == typeof(ScheduleTemplate)
                                 || owned == typeof(ScheduleException)
                ? DeleteBehavior.Cascade
                : DeleteBehavior.Restrict;
        }
    }

    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
        value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc),
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private sealed class NullableUtcConverter() : ValueConverter<DateTime?, DateTime?>(
        value => value == null ? null : value.Value.Kind == DateTimeKind.Local
            ? value.Value.ToUniversalTime() : DateTime.SpecifyKind(value.Value, DateTimeKind.Utc),
        value => value == null ? null : DateTime.SpecifyKind(value.Value, DateTimeKind.Utc));
}

public class AppDbContextFactory(IDbContextFactory<AppDbContext> inner) : IAppDbContextFactory
{
    public async Task<IAppDbContext> CreateAsync(CancellationToken cancellationToken = default) =>
        await inner.CreateDbContextAsync(cancellationToken);
}

public class PostgresErrorClassifier : IDbErrorClassifier
{
    public bool IsUniqueViolation(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException!)
        {
            if (current is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }) return true;
        }

        return false;
    }
}
