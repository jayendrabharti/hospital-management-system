using Microsoft.EntityFrameworkCore;
using SmartHospital.Domain.Operations;

namespace SmartHospital.Application.Common;

public class AuditService(IAppDbContextFactory dbFactory, ICurrentUser currentUser, TimeProvider clock)
{
    public async Task RecordAsync(string action, string entityType, int? entityId, int? hospitalId, string? details = null)
    {
        var user = await currentUser.GetAsync();
        await using var db = await dbFactory.CreateAsync();
        db.AuditLogs.Add(new AuditLog
        {
            UserId = user?.UserId ?? "system",
            UserName = user?.DisplayName ?? "System",
            HospitalId = hospitalId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Details = details,
            AtUtc = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>Platform admins pass null to see everything; hospital admins must pass their hospital.</summary>
    internal async Task<List<AuditLog>> ReadAsync(int? hospitalId, int take)
    {
        await using var db = await dbFactory.CreateAsync();
        return await db.AuditLogs.AsNoTracking()
            .Where(a => hospitalId == null || a.HospitalId == hospitalId)
            .OrderByDescending(a => a.AtUtc).Take(take).ToListAsync();
    }
}

public class AuditQueryService(AccessGuard access, AuditService audit)
{
    public async Task<List<AuditLog>> ForHospitalAsync(int hospitalId, int take = 100)
    {
        await access.RequireHospitalAsync(hospitalId, Domain.Common.Roles.HospitalAdmin);
        return await audit.ReadAsync(hospitalId, take);
    }

    public async Task<List<AuditLog>> ForPlatformAsync(int take = 100)
    {
        await access.RequireRoleAsync(Domain.Common.Roles.PlatformAdmin);
        return await audit.ReadAsync(null, take);
    }
}
