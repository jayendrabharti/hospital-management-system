using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Ai;
using SmartHospital.Application.Common;
using SmartHospital.Application.Scheduling;
using SmartHospital.Domain.Appointments;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.AI.Insights;

/// <summary>Turns a hospital's recent history into the figures shown on the insights dashboard.</summary>
public class InsightsAggregator(IAppDbContextFactory dbFactory, TimeProvider clock) : IInsightsAggregator
{
    private const int Weeks = 12;
    private const int PeakDays = 90;

    public async Task<HospitalInsights> BuildAsync(int hospitalId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateAsync(cancellationToken);
        var hospital = await db.Hospitals.AsNoTracking().SingleAsync(h => h.Id == hospitalId, cancellationToken);
        var zone = HospitalTime.Zone(hospital.TimeZoneId);
        var now = clock.GetUtcNow().UtcDateTime;
        var today = HospitalTime.LocalDate(now, zone);
        var thisWeek = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var firstWeek = thisWeek.AddDays(-7 * Weeks);
        var since = HospitalTime.UtcRange(Min(firstWeek, today.AddDays(-PeakDays)), today, zone).StartUtc;

        var visits = (await db.Appointments.AsNoTracking()
                .Where(a => a.Affiliation.HospitalId == hospitalId && a.StartUtc >= since && a.StartUtc < now
                            && a.Status != AppointmentStatus.Rescheduled)
                .Select(a => new
                {
                    a.AffiliationId, a.Affiliation.DepartmentId, a.StartUtc, a.Status, a.CheckedInAtUtc, a.StartedAtUtc,
                })
                .ToListAsync(cancellationToken))
            .Select(a => new Visit(
                a.AffiliationId, a.DepartmentId, a.StartUtc, HospitalTime.ToLocal(a.StartUtc, zone), a.Status,
                AppointmentRules.WaitTime(a.StartUtc, a.CheckedInAtUtc, a.StartedAtUtc)?.TotalMinutes))
            .ToList();

        var recent = visits.Where(v => v.StartUtc >= now.AddDays(-30)).ToList();
        var previous = visits.Where(v => v.StartUtc >= now.AddDays(-60) && v.StartUtc < now.AddDays(-30)).ToList();
        var attended = recent.Where(Held).ToList();
        var closed = recent.Count(v => v.Status is AppointmentStatus.Completed or AppointmentStatus.NoShow);

        var peaks = visits.Where(v => v.StartUtc >= now.AddDays(-PeakDays) && Held(v))
            .GroupBy(v => (v.Local.DayOfWeek, v.Local.Hour))
            .Select(g => new HeatCell(g.Key.DayOfWeek, g.Key.Hour, g.Count()))
            .OrderBy(c => c.Day).ThenBy(c => c.Hour).ToList();

        var weekly = Enumerable.Range(0, Weeks).Select(i =>
        {
            var start = firstWeek.AddDays(7 * i);
            var inWeek = visits.Where(v =>
            {
                var date = DateOnly.FromDateTime(v.Local);
                return date >= start && date < start.AddDays(7);
            }).ToList();
            return new WeeklyPoint(start, Average(inWeek), inWeek.Count(Held),
                inWeek.Count(v => v.Status == AppointmentStatus.NoShow),
                inWeek.Count(v => v.Status == AppointmentStatus.Cancelled));
        }).ToList();

        // Utilisation: seats taken against seats the schedules offered over the last 30 complete days.
        var from = today.AddDays(-30);
        var to = today.AddDays(-1);
        var window = HospitalTime.UtcRange(from, to, zone);
        var affiliations = await db.Affiliations.AsNoTracking().Where(a => a.HospitalId == hospitalId)
            .Include(a => a.Doctor).Include(a => a.Department).Include(a => a.Hospital)
            .Include(a => a.Templates).Include(a => a.Exceptions.Where(e => e.Date >= from && e.Date <= to))
            .AsSplitQuery().ToListAsync(cancellationToken);

        var utilisation = affiliations.Select(a =>
        {
            var input = AvailabilityService.EngineInput(a, new Dictionary<DateTime, int>(), from, to, now);
            var offered = 0;
            for (var date = from; date <= to; date = date.AddDays(1))
                offered += SlotEngine.SessionSlots(date, input).Count * a.SlotCapacity;
            var booked = visits.Count(v => v.AffiliationId == a.Id && v.StartUtc >= window.StartUtc
                                           && v.StartUtc < window.EndUtc && Held(v));
            return new DoctorUtilisation(a.Doctor.FullName, a.Department.Name, booked, offered);
        }).Where(u => u.OfferedSlots > 0 || u.BookedSlots > 0).OrderByDescending(u => u.Rate).ToList();

        var forecasts = (await db.Forecasts.AsNoTracking()
                .Where(f => f.HospitalId == hospitalId && f.ItemId == null && f.Date >= today)
                .ToListAsync(cancellationToken))
            .GroupBy(f => f.DepartmentId).ToDictionary(g => g.Key, g => g.Sum(f => f.Value));
        var departments = (await db.Departments.AsNoTracking().Where(d => d.HospitalId == hospitalId)
                .OrderBy(d => d.Name).ToListAsync(cancellationToken))
            .Select(d => new DepartmentDemand(d.Name,
                attended.Count(v => v.DepartmentId == d.Id),
                forecasts.GetValueOrDefault(d.Id),
                Average(recent.Where(v => v.DepartmentId == d.Id))))
            .ToList();

        var movements = await db.StockMovements.AsNoTracking()
            .Where(m => m.HospitalId == hospitalId && m.AtUtc >= now.AddDays(-90)
                        && (m.Type == StockMovementType.Consumption || m.Type == StockMovementType.Wastage))
            .Select(m => new { m.ItemId, m.Type, m.AtUtc, m.Quantity }).ToListAsync(cancellationToken);
        var onHand = (await db.StockBatches.AsNoTracking()
                .Where(b => b.Location.HospitalId == hospitalId && b.ExpiryDate >= today)
                .GroupBy(b => b.ItemId).Select(g => new { ItemId = g.Key, Total = g.Sum(b => b.QuantityOnHand) })
                .ToListAsync(cancellationToken))
            .ToDictionary(x => x.ItemId, x => x.Total);
        var itemIds = movements.Select(m => m.ItemId).Concat(onHand.Keys).Distinct().ToList();
        var items = (await db.InventoryItems.AsNoTracking().Where(i => itemIds.Contains(i.Id))
                .ToListAsync(cancellationToken))
            .Select(i => new ItemUsage(i.Name, i.Category.ToString(),
                movements.Where(m => m.ItemId == i.Id && m.Type == StockMovementType.Consumption
                                     && m.AtUtc >= now.AddDays(-30)).Sum(m => m.Quantity),
                movements.Where(m => m.ItemId == i.Id && m.Type == StockMovementType.Consumption
                                     && m.AtUtc >= now.AddDays(-60) && m.AtUtc < now.AddDays(-30)).Sum(m => m.Quantity),
                movements.Where(m => m.ItemId == i.Id && m.Type == StockMovementType.Wastage).Sum(m => m.Quantity),
                onHand.GetValueOrDefault(i.Id)))
            .OrderByDescending(i => i.ConsumedLast30Days).ToList();

        var openAlerts = await db.InventoryAlerts.CountAsync(
            a => a.HospitalId == hospitalId && a.Status != AlertStatus.Resolved, cancellationToken);

        var offeredTotal = utilisation.Sum(u => u.OfferedSlots);
        return new HospitalInsights(
            hospital.Name,
            attended.Count,
            Average(recent),
            Average(previous),
            closed == 0 ? 0 : (double)recent.Count(v => v.Status == AppointmentStatus.NoShow) / closed,
            recent.Count == 0 ? 0 : (double)recent.Count(v => v.Status == AppointmentStatus.Cancelled) / recent.Count,
            offeredTotal == 0 ? 0 : (double)utilisation.Sum(u => u.BookedSlots) / offeredTotal,
            openAlerts,
            peaks, weekly, utilisation, departments, items);
    }

    private static bool Held(Visit v) => AppointmentRules.HoldsSeat(v.Status);

    private static double? Average(IEnumerable<Visit> visits)
    {
        var waits = visits.Where(v => v.WaitMinutes is not null).Select(v => v.WaitMinutes!.Value).ToList();
        return waits.Count == 0 ? null : waits.Average();
    }

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    private sealed record Visit(
        int AffiliationId, int DepartmentId, DateTime StartUtc, DateTime Local, AppointmentStatus Status, double? WaitMinutes);
}
