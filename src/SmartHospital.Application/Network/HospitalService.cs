using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Common;
using SmartHospital.Application.Notifications;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;
using SmartHospital.Domain.Network;
using SmartHospital.Domain.Operations;

namespace SmartHospital.Application.Network;

public sealed record NetworkStats(
    int ApprovedHospitals, int PendingHospitals, int Doctors, int Patients, int AppointmentsLast30Days, int UpcomingAppointments);

/// <summary>Hospital registration, platform approval and the hospital's own profile.</summary>
public class HospitalService(
    IAppDbContextFactory dbFactory,
    AccessGuard access,
    IUserAccountService accounts,
    Notifier notifier,
    AuditService audit,
    TimeProvider clock)
{
    /// <summary>Public: creates a pending hospital and its first administrator.</summary>
    public async Task<Result<int>> RegisterAsync(RegisterHospitalRequest request)
    {
        if (new RegisterHospitalValidator().ErrorFor(request) is { } error) return Result.Fail<int>(error);

        var profile = request.Hospital;
        await using (var check = await dbFactory.CreateAsync())
        {
            if (await check.Hospitals.AnyAsync(h => h.Name == profile.Name.Trim() && h.City == profile.City.Trim()))
                return Result.Fail<int>("A hospital with this name is already registered in that city.");
        }

        var account = await accounts.CreateAsync(
            request.AdminEmail.Trim(), request.AdminName.Trim(), request.Password, Roles.HospitalAdmin);
        if (!account.Succeeded) return Result.Fail<int>(account.Error!);

        var now = clock.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateAsync();
        var hospital = new Hospital { CreatedAtUtc = now };
        Apply(hospital, profile);
        db.Hospitals.Add(hospital);
        db.StockLocations.Add(new StockLocation
        {
            Hospital = hospital, Type = StockLocationType.CentralPharmacy, Name = "Central pharmacy",
        });
        db.StaffMemberships.Add(new StaffMembership
        {
            Hospital = hospital, UserId = account.Value, Role = Roles.HospitalAdmin,
            FullName = request.AdminName.Trim(), Email = request.AdminEmail.Trim(), CreatedAtUtc = now,
        });
        await db.SaveChangesAsync();

        await notifier.SendToPlatformAdminsAsync(new Notice(NotificationType.System,
            "Hospital awaiting approval", $"{hospital.Name} ({hospital.City}) has registered.", "/platform/hospitals"));

        return Result.Ok(hospital.Id);
    }

    public async Task<List<Hospital>> ListForPlatformAsync()
    {
        await access.RequireRoleAsync(Roles.PlatformAdmin);
        await using var db = await dbFactory.CreateAsync();
        return await db.Hospitals.AsNoTracking()
            .OrderBy(h => h.Status).ThenByDescending(h => h.CreatedAtUtc).ToListAsync();
    }

    public async Task<Result> SetStatusAsync(int hospitalId, HospitalStatus status)
    {
        await access.RequireRoleAsync(Roles.PlatformAdmin);
        await using var db = await dbFactory.CreateAsync();
        var hospital = await db.Hospitals.FindAsync(hospitalId);
        if (hospital is null) return Result.Fail("Hospital not found.");

        hospital.Status = status;
        if (status == HospitalStatus.Approved) hospital.ApprovedAtUtc ??= clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync();

        await audit.RecordAsync($"Hospital {status}", nameof(Hospital), hospitalId, hospitalId, hospital.Name);
        await notifier.SendToHospitalRoleAsync(hospitalId, Roles.HospitalAdmin, new Notice(NotificationType.System,
            $"Hospital {status.ToString().ToLowerInvariant()}",
            $"{hospital.Name} is now {status.ToString().ToLowerInvariant()}.", "/admin/hospital"));
        return Result.Ok();
    }

    public async Task<NetworkStats> GetNetworkStatsAsync()
    {
        await access.RequireRoleAsync(Roles.PlatformAdmin);
        var now = clock.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateAsync();
        return new NetworkStats(
            await db.Hospitals.CountAsync(h => h.Status == HospitalStatus.Approved),
            await db.Hospitals.CountAsync(h => h.Status == HospitalStatus.Pending),
            await db.Doctors.CountAsync(),
            await db.Patients.CountAsync(),
            await db.Appointments.CountAsync(a => a.StartUtc >= now.AddDays(-30) && a.StartUtc < now && a.IsActive),
            await db.Appointments.CountAsync(a => a.StartUtc >= now && a.IsActive));
    }

    /// <summary>Hospitals the signed-in staff member belongs to, in any of the given roles.</summary>
    public async Task<List<Hospital>> ListMineAsync(params string[] roles)
    {
        if (await access.FindUserAsync() is not { } user) return [];
        var wanted = roles.Length > 0 ? roles : Roles.HospitalStaff;
        await using var db = await dbFactory.CreateAsync();
        return await db.StaffMemberships.AsNoTracking()
            .Where(m => m.UserId == user.UserId && wanted.Contains(m.Role))
            .Select(m => m.Hospital).Distinct().OrderBy(h => h.Name).ToListAsync();
    }

    public async Task<Result> UpdateProfileAsync(int hospitalId, HospitalProfile profile)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        if (new HospitalProfileValidator().ErrorFor(profile) is { } error) return Result.Fail(error);

        await using var db = await dbFactory.CreateAsync();
        var hospital = await db.Hospitals.FindAsync(hospitalId);
        if (hospital is null) return Result.Fail("Hospital not found.");
        Apply(hospital, profile);
        await db.SaveChangesAsync();
        return Result.Ok();
    }

    private static void Apply(Hospital hospital, HospitalProfile profile)
    {
        hospital.Name = profile.Name.Trim();
        hospital.Address = profile.Address.Trim();
        hospital.City = profile.City.Trim();
        hospital.Phone = profile.Phone.Trim();
        hospital.Description = profile.Description?.Trim();
        hospital.TimeZoneId = profile.TimeZoneId;
    }
}
