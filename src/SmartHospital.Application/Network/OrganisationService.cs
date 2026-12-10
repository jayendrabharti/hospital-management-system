using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Common;
using SmartHospital.Application.Notifications;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;
using SmartHospital.Domain.Network;
using SmartHospital.Domain.Operations;

namespace SmartHospital.Application.Network;

/// <summary>Departments, staff accounts and doctor affiliations, managed by a hospital admin.</summary>
public class OrganisationService(
    IAppDbContextFactory dbFactory,
    AccessGuard access,
    IUserAccountService accounts,
    Notifier notifier,
    AuditService audit,
    TimeProvider clock)
{
    public const string AwaitingApproval =
        "Staff and doctors can be added once the platform administrator has approved the hospital.";

    /// <summary>
    /// Registration is open to anyone, so an unapproved hospital must not be able to create accounts
    /// for other people's email addresses.
    /// </summary>
    private async Task<bool> IsApprovedAsync(int hospitalId)
    {
        await using var db = await dbFactory.CreateAsync();
        return await db.Hospitals.AnyAsync(h => h.Id == hospitalId && h.Status == HospitalStatus.Approved);
    }

    // ---- Departments ----

    public async Task<List<Department>> ListDepartmentsAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalStaff);
        await using var db = await dbFactory.CreateAsync();
        return await db.Departments.AsNoTracking().Where(d => d.HospitalId == hospitalId)
            .OrderBy(d => d.Name).ToListAsync();
    }

    public async Task<Result> SaveDepartmentAsync(int hospitalId, DepartmentInput input)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        if (new DepartmentValidator().ErrorFor(input) is { } error) return Result.Fail(error);

        var name = input.Name.Trim();
        await using var db = await dbFactory.CreateAsync();
        if (await db.Departments.AnyAsync(d => d.HospitalId == hospitalId && d.Name == name && d.Id != input.Id))
            return Result.Fail("This hospital already has a department with that name.");

        if (input.Id == 0)
        {
            var department = new Department { HospitalId = hospitalId, Name = name, Specialty = input.Specialty.Trim() };
            db.Departments.Add(department);
            db.StockLocations.Add(new StockLocation
            {
                HospitalId = hospitalId, Department = department, Type = StockLocationType.Department, Name = name,
            });
        }
        else
        {
            var department = await db.Departments.FirstOrDefaultAsync(d => d.Id == input.Id && d.HospitalId == hospitalId);
            if (department is null) return Result.Fail("Department not found.");
            department.Name = name;
            department.Specialty = input.Specialty.Trim();
            var location = await db.StockLocations.FirstOrDefaultAsync(l => l.DepartmentId == department.Id);
            if (location is not null) location.Name = name;
        }

        await db.SaveChangesAsync();
        return Result.Ok();
    }

    public async Task<Result> DeleteDepartmentAsync(int hospitalId, int departmentId)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        await using var db = await dbFactory.CreateAsync();
        var department = await db.Departments.FirstOrDefaultAsync(d => d.Id == departmentId && d.HospitalId == hospitalId);
        if (department is null) return Result.Fail("Department not found.");

        if (await db.Affiliations.AnyAsync(a => a.DepartmentId == departmentId))
            return Result.Fail("Doctors are attached to this department, so it cannot be deleted.");

        var location = await db.StockLocations.FirstOrDefaultAsync(l => l.DepartmentId == departmentId);
        if (location is not null)
        {
            var used = await db.StockBatches.AnyAsync(b => b.LocationId == location.Id)
                       || await db.StockMovements.AnyAsync(m => m.FromLocationId == location.Id || m.ToLocationId == location.Id)
                       || await db.AllocationRequests.AnyAsync(r => r.DepartmentId == departmentId && r.Source == AllocationSource.Manual);
            if (used) return Result.Fail("This department has stock history, so it cannot be deleted.");
            db.InventoryAlerts.RemoveRange(db.InventoryAlerts.Where(a => a.LocationId == location.Id));
            db.StockLocations.Remove(location);
        }

        db.AllocationRequests.RemoveRange(db.AllocationRequests.Where(r => r.DepartmentId == departmentId));
        db.ItemPolicies.RemoveRange(db.ItemPolicies.Where(p => p.DepartmentId == departmentId));
        db.Departments.Remove(department);
        await db.SaveChangesAsync();
        return Result.Ok();
    }

    // ---- Staff ----

    public async Task<List<StaffMembership>> ListStaffAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        await using var db = await dbFactory.CreateAsync();
        return await db.StaffMemberships.AsNoTracking().Where(m => m.HospitalId == hospitalId)
            .OrderBy(m => m.Role).ThenBy(m => m.FullName).ToListAsync();
    }

    public async Task<Result<ProvisionedAccount>> AddStaffAsync(int hospitalId, StaffInput input)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        if (new StaffValidator().ErrorFor(input) is { } error) return Result.Fail<ProvisionedAccount>(error);
        if (!await IsApprovedAsync(hospitalId)) return Result.Fail<ProvisionedAccount>(AwaitingApproval);

        var account = await accounts.ProvisionAsync(input.Email.Trim(), input.FullName.Trim(), input.Role);
        if (!account.Succeeded) return account;

        await using var db = await dbFactory.CreateAsync();
        if (await db.StaffMemberships.AnyAsync(m =>
                m.HospitalId == hospitalId && m.UserId == account.Value.UserId && m.Role == input.Role))
            return Result.Fail<ProvisionedAccount>("That person already holds this role here.");

        db.StaffMemberships.Add(new StaffMembership
        {
            HospitalId = hospitalId, UserId = account.Value.UserId, Role = input.Role,
            FullName = input.FullName.Trim(), Email = input.Email.Trim(), CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync();

        await audit.RecordAsync("Staff added", nameof(StaffMembership), null, hospitalId, $"{input.Email} as {input.Role}");
        await notifier.SendAsync([account.Value.UserId], new Notice(NotificationType.System,
            "You have been added to a hospital", $"You now have the {input.Role} role."));
        return account;
    }

    public async Task<Result> RemoveStaffAsync(int hospitalId, int membershipId)
    {
        var user = await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        await using var db = await dbFactory.CreateAsync();
        var membership = await db.StaffMemberships.FirstOrDefaultAsync(m => m.Id == membershipId && m.HospitalId == hospitalId);
        if (membership is null) return Result.Fail("Staff member not found.");
        if (membership.UserId == user.UserId && membership.Role == Roles.HospitalAdmin)
            return Result.Fail("You cannot remove your own administrator role.");

        db.StaffMemberships.Remove(membership);
        await db.SaveChangesAsync();
        if (!await db.StaffMemberships.AnyAsync(m => m.UserId == membership.UserId && m.Role == membership.Role))
            await accounts.RemoveRoleAsync(membership.UserId, membership.Role);

        await audit.RecordAsync("Staff removed", nameof(StaffMembership), membershipId, hospitalId,
            $"{membership.Email} as {membership.Role}");
        return Result.Ok();
    }

    // ---- Doctors ----

    public async Task<List<DoctorAffiliation>> ListAffiliationsAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalStaff);
        await using var db = await dbFactory.CreateAsync();
        return await db.Affiliations.AsNoTracking()
            .Include(a => a.Doctor).Include(a => a.Department)
            .Where(a => a.HospitalId == hospitalId)
            .OrderByDescending(a => a.IsActive).ThenBy(a => a.Department.Name).ThenBy(a => a.Doctor.FullName)
            .ToListAsync();
    }

    /// <summary>Lets the admin see that a doctor already exists in the network before adding them.</summary>
    public async Task<Doctor?> FindDoctorByEmailAsync(int hospitalId, string email)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        var wanted = email.Trim().ToLower();
        await using var db = await dbFactory.CreateAsync();
        return await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Email.ToLower() == wanted);
    }

    /// <summary>Links a doctor to a department, reusing the network-wide doctor record when there is one.</summary>
    public async Task<Result<ProvisionedAccount>> AddDoctorAsync(int hospitalId, AddDoctorRequest request)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        if (new AddDoctorValidator().ErrorFor(request) is { } error) return Result.Fail<ProvisionedAccount>(error);
        if (!await IsApprovedAsync(hospitalId)) return Result.Fail<ProvisionedAccount>(AwaitingApproval);

        var email = request.Email.Trim();
        await using var db = await dbFactory.CreateAsync();
        if (!await db.Departments.AnyAsync(d => d.Id == request.Settings.DepartmentId && d.HospitalId == hospitalId))
            return Result.Fail<ProvisionedAccount>("Choose a department of this hospital.");

        var lowered = email.ToLower();
        var doctor = await db.Doctors.FirstOrDefaultAsync(d => d.Email.ToLower() == lowered);
        if (doctor is not null && await db.Affiliations.AnyAsync(a =>
                a.DoctorId == doctor.Id && a.DepartmentId == request.Settings.DepartmentId))
            return Result.Fail<ProvisionedAccount>("That doctor is already attached to this department.");

        var account = await accounts.ProvisionAsync(email, request.FullName.Trim(), Roles.Doctor);
        if (!account.Succeeded) return account;

        if (doctor is null)
        {
            doctor = new Doctor
            {
                UserId = account.Value.UserId, Email = email, FullName = request.FullName.Trim(),
                Specialization = request.Specialization.Trim(), Qualifications = request.Qualifications.Trim(),
                YearsExperience = request.YearsExperience, Bio = request.Bio?.Trim(),
            };
            db.Doctors.Add(doctor);
        }
        else
        {
            doctor.UserId ??= account.Value.UserId;
        }

        db.Affiliations.Add(new DoctorAffiliation
        {
            Doctor = doctor, HospitalId = hospitalId, DepartmentId = request.Settings.DepartmentId,
            SlotMinutes = request.Settings.SlotMinutes, SlotCapacity = request.Settings.SlotCapacity,
            ConsultationFee = request.Settings.ConsultationFee,
        });
        await db.SaveChangesAsync();

        await audit.RecordAsync("Doctor affiliated", nameof(Doctor), doctor.Id, hospitalId, email);
        await notifier.SendAsync([doctor.UserId], new Notice(NotificationType.Schedule,
            "New hospital affiliation", "A hospital has added you. Set your weekly sessions.", "/doctor/availability"));
        return account;
    }

    public async Task<Result> UpdateAffiliationAsync(int hospitalId, int affiliationId, AffiliationSettings settings, bool isActive)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        if (new AffiliationSettingsValidator().ErrorFor(settings) is { } error) return Result.Fail(error);

        await using var db = await dbFactory.CreateAsync();
        var affiliation = await db.Affiliations.FirstOrDefaultAsync(a => a.Id == affiliationId && a.HospitalId == hospitalId);
        if (affiliation is null) return Result.Fail("Affiliation not found.");
        if (!await db.Departments.AnyAsync(d => d.Id == settings.DepartmentId && d.HospitalId == hospitalId))
            return Result.Fail("Choose a department of this hospital.");

        var now = clock.GetUtcNow().UtcDateTime;
        var upcoming = db.Appointments.Where(a => a.AffiliationId == affiliationId && a.IsActive && a.StartUtc > now);
        if (!isActive && affiliation.IsActive && await upcoming.AnyAsync())
            return Result.Fail("This doctor has upcoming appointments here. Cancel or move them first.");
        if (settings.SlotCapacity < affiliation.SlotCapacity && await upcoming.AnyAsync(a => a.SeatNo > settings.SlotCapacity))
            return Result.Fail("Some upcoming slots already hold more patients than the new limit.");

        affiliation.DepartmentId = settings.DepartmentId;
        affiliation.SlotMinutes = settings.SlotMinutes;
        affiliation.SlotCapacity = settings.SlotCapacity;
        affiliation.ConsultationFee = settings.ConsultationFee;
        affiliation.IsActive = isActive;
        await db.SaveChangesAsync();
        return Result.Ok();
    }
}
