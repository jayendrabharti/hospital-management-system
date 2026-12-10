using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Common;
using SmartHospital.Application.Scheduling;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Network;
using SmartHospital.Domain.Operations;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Ai;

public sealed record RecommendationQuery(
    IReadOnlyCollection<int> AffiliationIds,
    int? PatientId = null,
    DateOnly? From = null,
    DateOnly? To = null,
    TimeOfDayPreference? Preference = null,
    int? ReplacingAppointmentId = null,
    int Top = 5);

/// <summary>Assembles slot candidates with their context and asks the recommender to rank them.</summary>
public class RecommendationService(
    IAppDbContextFactory dbFactory,
    AvailabilityService availability,
    ISlotRecommender recommender,
    TimeProvider clock)
{
    private const int DefaultHorizonDays = 14;
    private const int HistoryDays = 90;

    /// <summary>Suggestions for moving one appointment: the same doctor first, anywhere they practise.</summary>
    public async Task<IReadOnlyList<SlotRecommendation>> ForRescheduleAsync(int appointmentId, int top = 5)
    {
        await using var db = await dbFactory.CreateAsync();
        var current = await db.Appointments.AsNoTracking().Where(a => a.Id == appointmentId)
            .Select(a => new { a.PatientId, a.Affiliation.DoctorId, a.Affiliation.Hospital.City })
            .FirstOrDefaultAsync();
        if (current is null) return [];

        var affiliations = await db.Affiliations.AsNoTracking()
            .Where(a => a.DoctorId == current.DoctorId && a.IsActive && a.Hospital.City == current.City)
            .Select(a => a.Id).ToListAsync();

        return await RecommendAsync(new RecommendationQuery(
            affiliations, current.PatientId, ReplacingAppointmentId: appointmentId, Top: top));
    }

    public async Task<IReadOnlyList<SlotRecommendation>> RecommendAsync(RecommendationQuery query)
    {
        if (query.AffiliationIds.Count == 0) return [];

        var now = clock.GetUtcNow().UtcDateTime;
        var utcToday = DateOnly.FromDateTime(now);
        // West of UTC the UTC date is already tomorrow in the evening. Start a day early so tonight's
        // slots are not lost; the slot engine drops past times anyway.
        var from = query.From ?? utcToday.AddDays(-1);
        var to = query.To ?? utcToday.AddDays(DefaultHorizonDays);

        var slots = await availability.GetSlotsAsync(query.AffiliationIds, from, to);
        if (slots.Values.All(s => s.Count == 0)) return [];

        await using var db = await dbFactory.CreateAsync();
        var affiliations = await db.Affiliations.AsNoTracking()
            .Where(a => query.AffiliationIds.Contains(a.Id))
            .Include(a => a.Doctor).Include(a => a.Hospital)
            .ToDictionaryAsync(a => a.Id);

        var preference = query.Preference ?? TimeOfDayPreference.Any;
        List<(DateTime Start, DateTime End)> busy = [];
        if (query.PatientId is { } patientId)
        {
            if (query.Preference is null)
                preference = await db.Patients.Where(p => p.Id == patientId)
                    .Select(p => p.PreferredTimeOfDay).FirstOrDefaultAsync();

            busy = (await db.Appointments.AsNoTracking()
                    .Where(a => a.PatientId == patientId && a.IsActive && a.EndUtc > now
                                && a.Id != query.ReplacingAppointmentId)
                    .Select(a => new { a.StartUtc, a.EndUtc }).ToListAsync())
                .Select(a => (a.StartUtc, a.EndUtc)).ToList();
        }

        var load = await LoadByAffiliationDayAsync(db, affiliations.Values.ToList(), from, to);
        var delays = await DelaysAsync(db, query.AffiliationIds, now);

        var candidates = new List<SlotCandidate>();
        foreach (var (affiliationId, list) in slots)
        {
            var a = affiliations[affiliationId];
            var zone = HospitalTime.Zone(a.Hospital.TimeZoneId);
            foreach (var slot in list)
            {
                if (busy.Any(b => b.Start < slot.EndUtc && b.End > slot.StartUtc)) continue;
                var date = HospitalTime.LocalDate(slot.StartUtc, zone);
                candidates.Add(new SlotCandidate(
                    slot, a.Hospital.TimeZoneId,
                    a.DoctorId, a.Doctor.FullName,
                    a.HospitalId, a.Hospital.Name,
                    a.Doctor.AvgRating, a.Doctor.RatingCount,
                    a.Hospital.AvgRating, a.Hospital.RatingCount,
                    a.ConsultationFee,
                    load.GetValueOrDefault((affiliationId, date)),
                    delays.TryGetValue(affiliationId, out var delay) ? delay : null));
            }
        }

        return recommender.Rank(candidates, preference, now, query.Top);
    }

    /// <summary>
    /// Load for a session day: how full the doctor already is, blended with the department's
    /// forecast demand relative to its capacity that day when a forecast exists.
    /// </summary>
    private async Task<Dictionary<(int, DateOnly), double>> LoadByAffiliationDayAsync(
        IAppDbContext db, List<DoctorAffiliation> wanted, DateOnly from, DateOnly to)
    {
        var departmentIds = wanted.Select(a => a.DepartmentId).Distinct().ToList();
        var everyone = await db.Affiliations.AsNoTracking()
            .Where(a => departmentIds.Contains(a.DepartmentId) && a.IsActive)
            .Include(a => a.Hospital)
            .Include(a => a.Templates)
            .Include(a => a.Exceptions.Where(e => e.Date >= from && e.Date <= to))
            .AsSplitQuery().ToListAsync();

        var ids = everyone.Select(a => a.Id).ToList();
        var windowStart = from.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var windowEnd = to.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var bookings = await db.Appointments.AsNoTracking()
            .Where(a => ids.Contains(a.AffiliationId) && a.IsActive && a.StartUtc >= windowStart && a.StartUtc < windowEnd)
            .Select(a => new { a.AffiliationId, a.StartUtc }).ToListAsync();

        var forecasts = (await db.Forecasts.AsNoTracking()
                .Where(f => departmentIds.Contains(f.DepartmentId) && f.ItemId == null && f.Date >= from && f.Date <= to)
                .ToListAsync())
            .ToDictionary(f => (f.DepartmentId, f.Date), f => f.Value);

        var now = clock.GetUtcNow().UtcDateTime;
        var bookedByDay = bookings
            .Join(everyone, b => b.AffiliationId, a => a.Id,
                (b, a) => (a.Id, Date: HospitalTime.LocalDate(b.StartUtc, HospitalTime.Zone(a.Hospital.TimeZoneId))))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());

        var capacity = new Dictionary<(int AffiliationId, DateOnly Date), int>();
        foreach (var a in everyone)
        {
            var input = AvailabilityService.EngineInput(a, new Dictionary<DateTime, int>(), from, to, now);
            for (var date = from; date <= to; date = date.AddDays(1))
                capacity[(a.Id, date)] = SlotEngine.SessionSlots(date, input).Count * a.SlotCapacity;
        }

        var result = new Dictionary<(int, DateOnly), double>();
        foreach (var a in wanted)
        {
            for (var date = from; date <= to; date = date.AddDays(1))
            {
                var own = capacity.GetValueOrDefault((a.Id, date));
                if (own == 0) continue;
                var fill = Math.Min(1, (double)bookedByDay.GetValueOrDefault((a.Id, date)) / own);

                if (forecasts.TryGetValue((a.DepartmentId, date), out var demand))
                {
                    var departmentCapacity = everyone.Where(x => x.DepartmentId == a.DepartmentId)
                        .Sum(x => capacity.GetValueOrDefault((x.Id, date)));
                    var expected = departmentCapacity == 0 ? 0 : Math.Min(1, demand / departmentCapacity);
                    result[(a.Id, date)] = (fill + expected) / 2;
                }
                else
                {
                    result[(a.Id, date)] = fill;
                }
            }
        }

        return result;
    }

    private static async Task<Dictionary<int, double>> DelaysAsync(
        IAppDbContext db, IReadOnlyCollection<int> affiliationIds, DateTime now)
    {
        var since = now.AddDays(-HistoryDays);
        var visits = await db.Appointments.AsNoTracking()
            .Where(a => affiliationIds.Contains(a.AffiliationId) && a.StartedAtUtc != null && a.StartUtc >= since)
            .Select(a => new { a.AffiliationId, a.StartUtc, a.StartedAtUtc }).ToListAsync();

        return visits.GroupBy(v => v.AffiliationId).ToDictionary(
            g => g.Key,
            g => g.Average(v => Math.Max(0, (v.StartedAtUtc!.Value - v.StartUtc).TotalMinutes)));
    }
}
