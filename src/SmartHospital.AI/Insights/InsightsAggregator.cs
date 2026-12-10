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
    private const int LookAheadDays = 14;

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
        var ahead = today.AddDays(LookAheadDays - 1);
        var window = HospitalTime.UtcRange(from, to, zone);
        var affiliations = await db.Affiliations.AsNoTracking().Where(a => a.HospitalId == hospitalId)
            .Include(a => a.Doctor).Include(a => a.Department).Include(a => a.Hospital)
            .Include(a => a.Templates).Include(a => a.Exceptions.Where(e => e.Date >= from && e.Date <= ahead))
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

        var bottlenecks = await BottlenecksAsync(db, hospitalId, affiliations, utilisation, forecasts, recent, previous,
            today, ahead, now, cancellationToken);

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
            peaks, weekly, utilisation, departments, items, bottlenecks);
    }

    /// <summary>Gathers what the bottleneck rules look at: the next two weeks against capacity, and recent trends.</summary>
    private static async Task<IReadOnlyList<Bottleneck>> BottlenecksAsync(
        IAppDbContext db, int hospitalId, List<Domain.Network.DoctorAffiliation> affiliations,
        List<DoctorUtilisation> utilisation, Dictionary<int, double> forecasts, List<Visit> recent, List<Visit> previous,
        DateOnly today, DateOnly ahead, DateTime now, CancellationToken cancellationToken)
    {
        var weekEnd = now.AddDays(7);
        var horizonEnd = now.AddDays(LookAheadDays);
        var booked = (await db.Appointments.AsNoTracking()
                .Where(a => a.Affiliation.HospitalId == hospitalId && a.IsActive && a.StartUtc >= now && a.StartUtc < horizonEnd)
                .Select(a => new { a.AffiliationId, a.StartUtc }).ToListAsync(cancellationToken))
            .ToLookup(a => a.AffiliationId);

        var future = affiliations.Where(a => a.IsActive).Select(a =>
        {
            var input = AvailabilityService.EngineInput(a, new Dictionary<DateTime, int>(), today, ahead, now);
            var slots = new List<DateTime>();
            for (var date = today; date <= ahead; date = date.AddDays(1))
                slots.AddRange(SlotEngine.SessionSlots(date, input).Where(s => s.StartUtc > now).Select(s => s.StartUtc));
            return (Affiliation: a,
                Offered14: slots.Count * a.SlotCapacity,
                Offered7: slots.Count(s => s < weekEnd) * a.SlotCapacity,
                Booked14: booked[a.Id].Count(),
                Booked7: booked[a.Id].Count(b => b.StartUtc < weekEnd));
        }).ToList();

        var departmentLoads = affiliations.GroupBy(a => (a.DepartmentId, a.Department.Name)).Select(g =>
        {
            var mine = future.Where(f => f.Affiliation.DepartmentId == g.Key.DepartmentId).ToList();
            var here = recent.Where(v => v.DepartmentId == g.Key.DepartmentId).ToList();
            return new DepartmentLoad(g.Key.Name, forecasts.GetValueOrDefault(g.Key.DepartmentId),
                mine.Sum(f => f.Booked14), mine.Sum(f => f.Offered14),
                Average(here), Average(previous.Where(v => v.DepartmentId == g.Key.DepartmentId)),
                here.Count(v => v.Status == AppointmentStatus.NoShow),
                here.Count(v => v.Status is AppointmentStatus.Completed or AppointmentStatus.NoShow));
        }).ToList();

        var doctorLoads = future.Select(f =>
        {
            var past = utilisation.FirstOrDefault(u => u.DoctorName == f.Affiliation.Doctor.FullName
                                                       && u.Department == f.Affiliation.Department.Name);
            return new DoctorLoad(f.Affiliation.Doctor.FullName, f.Affiliation.Department.Name,
                f.Booked7, f.Offered7, past?.Rate ?? 0, past?.OfferedSlots ?? 0);
        }).ToList();

        var shortages = await db.InventoryAlerts.AsNoTracking()
            .Where(a => a.HospitalId == hospitalId && a.Status != AlertStatus.Resolved
                        && (a.Type == AlertType.LowStock || a.Type == AlertType.ProjectedStockout))
            .Select(a => new { a.Item.Name, a.Severity }).ToListAsync(cancellationToken);
        var stock = new StockRiskSummary(shortages.Count(a => a.Severity == AlertSeverity.Critical),
            shortages.Select(a => a.Name).Distinct().Order().ToList());

        return BottleneckDetector.Detect(departmentLoads, doctorLoads, stock);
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
