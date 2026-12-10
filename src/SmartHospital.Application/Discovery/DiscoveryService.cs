using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Common;
using SmartHospital.Application.Scheduling;
using SmartHospital.Domain.Appointments;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Network;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Discovery;

public enum SearchSort { Soonest, DoctorRating, HospitalRating, LowestFee, ShortestWait }

public class SearchCriteria
{
    public string? Text { get; set; }
    public string? Specialty { get; set; }
    public string? City { get; set; }
    public int? HospitalId { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public double? MinRating { get; set; }
    public decimal? MinFee { get; set; }
    public decimal? MaxFee { get; set; }
    public SearchSort Sort { get; set; } = SearchSort.Soonest;
}

public sealed record DoctorCard(
    int AffiliationId, int DoctorId, string DoctorName, string Specialization, string Qualifications, int YearsExperience,
    double DoctorRating, int DoctorRatingCount,
    int HospitalId, string HospitalName, string City, string TimeZoneId, string DepartmentName,
    double HospitalRating, int HospitalRatingCount, double? HospitalWaitMinutes,
    decimal Fee, int SlotMinutes, DateTime? NextSlotUtc, int OpenSlots)
{
    public DateTime? NextSlotLocal => NextSlotUtc is { } utc ? HospitalTime.ToLocal(utc, TimeZoneId) : null;
}

public sealed record HospitalCard(
    int Id, string Name, string City, string Address, string Phone, string? Description, string TimeZoneId,
    double Rating, int RatingCount, double? AvgWaitMinutes,
    IReadOnlyList<string> Departments, int Doctors, decimal? LowestFee, DateTime? NextSlotUtc)
{
    public DateTime? NextSlotLocal => NextSlotUtc is { } utc ? HospitalTime.ToLocal(utc, TimeZoneId) : null;
}

public sealed record Review(int Stars, string? Comment, DateTime AtUtc);

public sealed record DoctorProfile(
    Doctor Doctor, IReadOnlyList<DoctorCard> Practices, IReadOnlyList<Review> Reviews);

public sealed record HospitalProfileView(
    HospitalCard Hospital, IReadOnlyList<DoctorCard> Doctors, IReadOnlyList<Review> Reviews);

public sealed record SearchFilters(
    IReadOnlyList<string> Cities, IReadOnlyList<string> Specialties, IReadOnlyList<(int Id, string Name)> Hospitals);

/// <summary>Public search and comparison. Only approved hospitals and active affiliations appear.</summary>
public class DiscoveryService(IAppDbContextFactory dbFactory, AvailabilityService availability, TimeProvider clock)
{
    private const int DefaultLookAheadDays = 14;
    private const int WaitHistoryDays = 90;

    public async Task<SearchFilters> GetFilterOptionsAsync()
    {
        await using var db = await dbFactory.CreateAsync();
        var listed = Listed(db);
        var hospitals = await db.Hospitals.AsNoTracking().Where(h => h.Status == HospitalStatus.Approved)
            .OrderBy(h => h.Name).Select(h => new { h.Id, h.Name, h.City }).ToListAsync();
        return new SearchFilters(
            hospitals.Select(h => h.City).Distinct().Order().ToList(),
            await listed.Select(a => a.Department.Specialty).Distinct().OrderBy(s => s).ToListAsync(),
            hospitals.Select(h => (h.Id, h.Name)).ToList());
    }

    public async Task<List<DoctorCard>> SearchDoctorsAsync(SearchCriteria criteria)
    {
        await using var db = await dbFactory.CreateAsync();
        var query = Listed(db);
        if (!string.IsNullOrWhiteSpace(criteria.Specialty))
            query = query.Where(a => a.Department.Specialty == criteria.Specialty);
        if (!string.IsNullOrWhiteSpace(criteria.City)) query = query.Where(a => a.Hospital.City == criteria.City);
        if (criteria.HospitalId is { } hospitalId) query = query.Where(a => a.HospitalId == hospitalId);
        if (criteria.MinRating is { } rating and > 0) query = query.Where(a => a.Doctor.AvgRating >= rating);
        if (criteria.MinFee is { } floor and > 0) query = query.Where(a => a.ConsultationFee >= floor);
        if (criteria.MaxFee is { } fee and > 0) query = query.Where(a => a.ConsultationFee <= fee);
        if (!string.IsNullOrWhiteSpace(criteria.Text))
        {
            var text = criteria.Text.Trim().ToLower(); // PostgreSQL compares text case-sensitively
            query = query.Where(a => a.Doctor.FullName.ToLower().Contains(text) || a.Doctor.Specialization.ToLower().Contains(text)
                                     || a.Department.Name.ToLower().Contains(text) || a.Hospital.Name.ToLower().Contains(text));
        }

        var cards = await CardsAsync(db, await query.OrderByDescending(a => a.Doctor.AvgRating).ThenBy(a => a.Id).Take(200).ToListAsync(), criteria.From, criteria.To);
        // Asking for particular dates means only doctors who actually have room then.
        if (criteria.From is not null || criteria.To is not null) cards = cards.Where(c => c.OpenSlots > 0).ToList();
        return Sort(cards, criteria.Sort);
    }

    public async Task<List<DoctorCard>> GetCardsAsync(IReadOnlyCollection<int> affiliationIds)
    {
        await using var db = await dbFactory.CreateAsync();
        var list = await Listed(db).Where(a => affiliationIds.Contains(a.Id)).ToListAsync();
        var cards = await CardsAsync(db, list, null, null);
        return affiliationIds.Select(id => cards.FirstOrDefault(c => c.AffiliationId == id))
            .Where(c => c is not null).Select(c => c!).ToList();
    }

    public async Task<DoctorProfile?> GetDoctorAsync(int doctorId)
    {
        await using var db = await dbFactory.CreateAsync();
        var practices = await Listed(db).Where(a => a.DoctorId == doctorId).ToListAsync();
        if (practices.Count == 0) return null;
        var doctor = await db.Doctors.AsNoTracking().SingleAsync(d => d.Id == doctorId);
        var reviews = await db.Ratings.AsNoTracking().Where(r => r.DoctorId == doctorId)
            .OrderByDescending(r => r.CreatedAtUtc).Take(10)
            .Select(r => new Review(r.DoctorStars, r.Comment, r.CreatedAtUtc)).ToListAsync();
        return new DoctorProfile(doctor, Sort(await CardsAsync(db, practices, null, null), SearchSort.Soonest), reviews);
    }

    public async Task<List<HospitalCard>> ListHospitalsAsync(string? city = null, IReadOnlyCollection<int>? ids = null)
    {
        await using var db = await dbFactory.CreateAsync();
        var hospitals = await db.Hospitals.AsNoTracking()
            .Where(h => h.Status == HospitalStatus.Approved
                        && (city == null || city == "" || h.City == city)
                        && (ids == null || ids.Contains(h.Id)))
            .Include(h => h.Departments).ToListAsync();
        var hospitalIds = hospitals.Select(h => h.Id).ToList();
        var affiliations = await Listed(db).Where(a => hospitalIds.Contains(a.HospitalId)).ToListAsync();
        var cards = await CardsAsync(db, affiliations, null, null);
        var waits = await WaitsAsync(db, hospitalIds);

        return hospitals.Select(h =>
            {
                var here = cards.Where(c => c.HospitalId == h.Id).ToList();
                return new HospitalCard(h.Id, h.Name, h.City, h.Address, h.Phone, h.Description, h.TimeZoneId,
                    h.AvgRating, h.RatingCount, waits.TryGetValue(h.Id, out var wait) ? wait : null,
                    h.Departments.Select(d => d.Name).Order().ToList(),
                    here.Select(c => c.DoctorId).Distinct().Count(),
                    here.Count == 0 ? null : here.Min(c => c.Fee),
                    here.Where(c => c.NextSlotUtc is not null).Select(c => c.NextSlotUtc).Min());
            })
            .OrderByDescending(h => h.Rating).ThenBy(h => h.Name).ToList();
    }

    public async Task<HospitalProfileView?> GetHospitalAsync(int hospitalId)
    {
        var card = (await ListHospitalsAsync(ids: [hospitalId])).FirstOrDefault();
        if (card is null) return null;
        var doctors = await SearchDoctorsAsync(new SearchCriteria { HospitalId = hospitalId });
        await using var db = await dbFactory.CreateAsync();
        var reviews = await db.Ratings.AsNoTracking().Where(r => r.HospitalId == hospitalId)
            .OrderByDescending(r => r.CreatedAtUtc).Take(10)
            .Select(r => new Review(r.HospitalStars, r.Comment, r.CreatedAtUtc)).ToListAsync();
        return new HospitalProfileView(card, doctors, reviews);
    }

    private static IQueryable<DoctorAffiliation> Listed(IAppDbContext db) =>
        db.Affiliations.AsNoTracking()
            .Include(a => a.Doctor).Include(a => a.Hospital).Include(a => a.Department)
            .Where(a => a.IsActive && a.Hospital.Status == HospitalStatus.Approved);

    private async Task<List<DoctorCard>> CardsAsync(
        IAppDbContext db, List<DoctorAffiliation> affiliations, DateOnly? from, DateOnly? to)
    {
        if (affiliations.Count == 0) return [];
        var utcToday = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        // A day early so hospitals west of UTC keep this evening's slots; past times are dropped anyway.
        var start = from ?? utcToday.AddDays(-1);
        var end = to ?? utcToday.AddDays(DefaultLookAheadDays);
        var slots = await availability.GetSlotsAsync(affiliations.Select(a => a.Id).ToList(), start, end);
        var waits = await WaitsAsync(db, affiliations.Select(a => a.HospitalId).Distinct().ToList());

        return affiliations.Select(a =>
        {
            var open = slots.GetValueOrDefault(a.Id) ?? [];
            return new DoctorCard(
                a.Id, a.DoctorId, a.Doctor.FullName, a.Doctor.Specialization, a.Doctor.Qualifications,
                a.Doctor.YearsExperience, a.Doctor.AvgRating, a.Doctor.RatingCount,
                a.HospitalId, a.Hospital.Name, a.Hospital.City, a.Hospital.TimeZoneId, a.Department.Name,
                a.Hospital.AvgRating, a.Hospital.RatingCount,
                waits.TryGetValue(a.HospitalId, out var wait) ? wait : null,
                a.ConsultationFee, a.SlotMinutes,
                open.Count > 0 ? open[0].StartUtc : null, open.Count);
        }).ToList();
    }

    private async Task<Dictionary<int, double>> WaitsAsync(IAppDbContext db, List<int> hospitalIds)
    {
        var since = clock.GetUtcNow().UtcDateTime.AddDays(-WaitHistoryDays);
        var visits = await db.Appointments.AsNoTracking()
            .Where(a => hospitalIds.Contains(a.Affiliation.HospitalId) && a.StartUtc >= since && a.StartedAtUtc != null)
            .Select(a => new { a.Affiliation.HospitalId, a.StartUtc, a.CheckedInAtUtc, a.StartedAtUtc }).ToListAsync();
        return visits.GroupBy(v => v.HospitalId).ToDictionary(
            g => g.Key,
            g => g.Average(v => AppointmentRules.WaitTime(v.StartUtc, v.CheckedInAtUtc, v.StartedAtUtc)!.Value.TotalMinutes));
    }

    private static List<DoctorCard> Sort(IEnumerable<DoctorCard> cards, SearchSort sort) => (sort switch
    {
        SearchSort.DoctorRating => cards.OrderByDescending(c => c.DoctorRating).ThenByDescending(c => c.DoctorRatingCount),
        SearchSort.HospitalRating => cards.OrderByDescending(c => c.HospitalRating).ThenByDescending(c => c.DoctorRating),
        SearchSort.LowestFee => cards.OrderBy(c => c.Fee).ThenByDescending(c => c.DoctorRating),
        SearchSort.ShortestWait => cards.OrderBy(c => c.HospitalWaitMinutes ?? double.MaxValue).ThenByDescending(c => c.DoctorRating),
        _ => cards.OrderBy(c => c.NextSlotUtc ?? DateTime.MaxValue).ThenByDescending(c => c.DoctorRating),
    }).ToList();
}
