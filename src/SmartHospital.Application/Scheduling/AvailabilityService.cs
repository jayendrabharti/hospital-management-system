using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Common;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Network;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Scheduling;

/// <summary>Loads schedules and bookings and hands them to the pure <see cref="SlotEngine"/>.</summary>
public class AvailabilityService(IAppDbContextFactory dbFactory, TimeProvider clock)
{
    public const int MaxRangeDays = 62;

    /// <summary>Today's date at the hospital that owns this affiliation's time zone.</summary>
    public DateOnly Today(string timeZoneId) =>
        HospitalTime.LocalDate(clock.GetUtcNow().UtcDateTime, HospitalTime.Zone(timeZoneId));

    public async Task<IReadOnlyList<AvailableSlot>> GetSlotsAsync(int affiliationId, DateOnly from, DateOnly to)
    {
        var all = await GetSlotsAsync([affiliationId], from, to);
        return all.GetValueOrDefault(affiliationId) ?? [];
    }

    /// <summary>Bookable slots per affiliation. Only active doctors at approved hospitals are included.</summary>
    public async Task<Dictionary<int, IReadOnlyList<AvailableSlot>>> GetSlotsAsync(
        IReadOnlyCollection<int> affiliationIds, DateOnly from, DateOnly to)
    {
        if (to > from.AddDays(MaxRangeDays)) to = from.AddDays(MaxRangeDays);
        if (affiliationIds.Count == 0 || to < from) return [];

        await using var db = await dbFactory.CreateAsync();
        var affiliations = await db.Affiliations.AsNoTracking()
            .Where(a => affiliationIds.Contains(a.Id) && a.IsActive && a.Hospital.Status == HospitalStatus.Approved)
            .Include(a => a.Hospital)
            .Include(a => a.Templates)
            .Include(a => a.Exceptions.Where(e => e.Date >= from && e.Date <= to))
            .AsSplitQuery()
            .ToListAsync();

        // A day of slack on each side covers every time zone offset.
        var windowStart = from.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var windowEnd = to.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var booked = (await db.Appointments.AsNoTracking()
                .Where(a => affiliationIds.Contains(a.AffiliationId) && a.IsActive
                            && a.StartUtc >= windowStart && a.StartUtc < windowEnd)
                .GroupBy(a => new { a.AffiliationId, a.StartUtc })
                .Select(g => new { g.Key.AffiliationId, g.Key.StartUtc, Count = g.Count() })
                .ToListAsync())
            .GroupBy(x => x.AffiliationId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(x => x.StartUtc, x => x.Count));

        var now = clock.GetUtcNow().UtcDateTime;
        return affiliations.ToDictionary(
            a => a.Id,
            a => SlotEngine.Compute(EngineInput(a, booked.GetValueOrDefault(a.Id) ?? [], from, to, now)));
    }

    public static SlotEngineInput EngineInput(
        DoctorAffiliation affiliation, IReadOnlyDictionary<DateTime, int> booked, DateOnly from, DateOnly to, DateTime now) =>
        new(affiliation.Id, affiliation.SlotMinutes, affiliation.SlotCapacity,
            HospitalTime.Zone(affiliation.Hospital.TimeZoneId),
            affiliation.Templates, affiliation.Exceptions, booked, from, to, now);
}
