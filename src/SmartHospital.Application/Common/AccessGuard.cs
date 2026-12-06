using Microsoft.EntityFrameworkCore;
using SmartHospital.Domain.Common;

namespace SmartHospital.Application.Common;

public class ForbiddenException(string message = "You do not have access to this.") : Exception(message);

/// <summary>Server-side authorisation. Pages hide what a role cannot do, but this is what enforces it.</summary>
public class AccessGuard(ICurrentUser currentUser, IAppDbContextFactory dbFactory)
{
    public Task<UserIdentity?> FindUserAsync() => currentUser.GetAsync();

    public async Task<UserIdentity> RequireUserAsync() =>
        await currentUser.GetAsync() ?? throw new ForbiddenException("Please sign in first.");

    public async Task<UserIdentity> RequireRoleAsync(params string[] roles)
    {
        var user = await RequireUserAsync();
        return roles.Any(user.IsInRole) ? user : throw new ForbiddenException();
    }

    public async Task<bool> HasHospitalAccessAsync(int hospitalId, params string[] staffRoles)
    {
        if (await currentUser.GetAsync() is not { } user) return false;
        await using var db = await dbFactory.CreateAsync();
        return await db.StaffMemberships.AnyAsync(
            m => m.UserId == user.UserId && m.HospitalId == hospitalId && staffRoles.Contains(m.Role));
    }

    /// <summary>Requires a staff membership at this hospital in one of the given roles.</summary>
    public async Task<UserIdentity> RequireHospitalAsync(int hospitalId, params string[] staffRoles)
    {
        var user = await RequireUserAsync();
        return await HasHospitalAccessAsync(hospitalId, staffRoles) ? user : throw new ForbiddenException();
    }

    public async Task<int?> FindDoctorIdAsync()
    {
        if (await currentUser.GetAsync() is not { } user || !user.IsInRole(Roles.Doctor)) return null;
        await using var db = await dbFactory.CreateAsync();
        return await db.Doctors.Where(d => d.UserId == user.UserId).Select(d => (int?)d.Id).FirstOrDefaultAsync();
    }

    public async Task<int> RequireDoctorIdAsync() =>
        await FindDoctorIdAsync() ?? throw new ForbiddenException("No doctor profile is linked to this account.");

    public async Task<int?> FindPatientIdAsync()
    {
        if (await currentUser.GetAsync() is not { } user) return null;
        await using var db = await dbFactory.CreateAsync();
        return await db.Patients.Where(p => p.UserId == user.UserId).Select(p => (int?)p.Id).FirstOrDefaultAsync();
    }
}
