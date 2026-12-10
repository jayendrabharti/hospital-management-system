using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SmartHospital.Application.Common;
using SmartHospital.Application.Notifications;
using SmartHospital.Application.Scheduling;
using SmartHospital.Domain.Appointments;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Network;
using SmartHospital.Domain.Operations;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Appointments;

public sealed record WaitlistView(
    int Id, int PatientId, string PatientName, string PatientPhone,
    int AffiliationId, int DoctorId, string DoctorName, string HospitalName, string DepartmentName, string TimeZoneId,
    DateOnly EarliestDate, DateOnly LatestDate, WaitlistStatus Status, DateTime CreatedAtUtc,
    DateTime? LastOfferedAtUtc, DateTime? LastOfferedSlotUtc, int OffersSent)
{
    public DateTime? LastOfferedSlotLocal =>
        LastOfferedSlotUtc is { } utc ? HospitalTime.ToLocal(utc, TimeZoneId) : null;
}

/// <summary>
/// Patients who could not find a time join a waitlist for a doctor. When a place opens in their dates
/// (a cancellation, a moved visit, an extra session, leave withdrawn) the longest-waiting patients are
/// told about a specific time, one patient per free place. Booking it is still their choice.
/// </summary>
public class WaitlistService(
    IAppDbContextFactory dbFactory,
    AccessGuard access,
    AvailabilityService availability,
    Notifier notifier,
    IRealtimeBus bus,
    TimeProvider clock,
    ILogger<WaitlistService> logger)
{
    public const int MaxActivePerPatient = 5;

    /// <summary>A place offered to one patient is kept for them this long before others hear of it.</summary>
    public static readonly TimeSpan OfferHold = TimeSpan.FromHours(2);

    private static readonly string[] FrontDesk = [Roles.Receptionist, Roles.HospitalAdmin];

    public async Task<Result<int>> JoinAsync(int affiliationId, DateOnly earliest, DateOnly latest)
    {
        if (await access.FindPatientIdAsync() is not { } patientId)
            return Result.Fail<int>("Only patients can join a waitlist. Complete your profile first.");

        await using var db = await dbFactory.CreateAsync();
        var affiliation = await db.Affiliations.AsNoTracking().Include(a => a.Hospital)
            .FirstOrDefaultAsync(a => a.Id == affiliationId && a.IsActive && a.Hospital.Status == HospitalStatus.Approved);
        if (affiliation is null) return Result.Fail<int>("This doctor is not taking bookings there.");

        var today = availability.Today(affiliation.Hospital.TimeZoneId);
        if (latest < earliest) return Result.Fail<int>("The last date is before the first.");
        if (earliest < today) return Result.Fail<int>("Pick dates from today onwards.");
        if (latest > today.AddDays(BookingService.BookingHorizonDays))
            return Result.Fail<int>($"Bookings open {BookingService.BookingHorizonDays} days ahead, so wait for dates within that.");

        var open = await availability.GetSlotsAsync(affiliationId, earliest, latest);
        if (open.Count > 0)
            return Result.Fail<int>($"There are free times in those dates, the first on {HospitalTime.ToLocal(open[0].StartUtc, affiliation.Hospital.TimeZoneId):ddd d MMM, h:mm tt}. Book one directly.");

        var mine = await db.WaitlistEntries.Where(w => w.PatientId == patientId && w.Status == WaitlistStatus.Waiting)
            .ToListAsync();
        var entry = mine.FirstOrDefault(w => w.AffiliationId == affiliationId);
        if (entry is null)
        {
            if (mine.Count >= MaxActivePerPatient)
                return Result.Fail<int>($"You can wait for at most {MaxActivePerPatient} doctors at once.");
            entry = new WaitlistEntry
            {
                PatientId = patientId, AffiliationId = affiliationId, CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
            };
            db.WaitlistEntries.Add(entry);
        }

        // Joining again just changes the dates; the patient keeps their place in the queue.
        entry.EarliestDate = earliest;
        entry.LatestDate = latest;
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException) { return Result.Fail<int>("You are already waiting for this doctor."); }

        Publish(affiliation.HospitalId);
        return Result.Ok(entry.Id);
    }

    /// <summary>The patient leaves, or the front desk removes them.</summary>
    public async Task<Result> LeaveAsync(int entryId)
    {
        var user = await access.RequireUserAsync();
        await using var db = await dbFactory.CreateAsync();
        var entry = await db.WaitlistEntries.Include(w => w.Patient).Include(w => w.Affiliation)
            .FirstOrDefaultAsync(w => w.Id == entryId);
        if (entry is null) return Result.Fail("Waitlist entry not found.");
        var allowed = entry.Patient.UserId == user.UserId
                      || await access.HasHospitalAccessAsync(entry.Affiliation.HospitalId, FrontDesk);
        if (!allowed) return Result.Fail("Waitlist entry not found.");
        if (!entry.IsActive) return Result.Fail("This entry is already closed.");

        entry.Close(WaitlistStatus.Cancelled, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync();
        Publish(entry.Affiliation.HospitalId);
        return Result.Ok();
    }

    public async Task<List<WaitlistView>> ListMineAsync()
    {
        if (await access.FindPatientIdAsync() is not { } patientId) return [];
        await using var db = await dbFactory.CreateAsync();
        return await Views(db.WaitlistEntries.AsNoTracking().Where(w => w.PatientId == patientId)
                .OrderByDescending(w => w.Status == WaitlistStatus.Waiting).ThenByDescending(w => w.CreatedAtUtc)
                .Take(50))
            .ToListAsync();
    }

    /// <summary>Who is waiting at this hospital, longest first, for the front desk.</summary>
    public async Task<List<WaitlistView>> ListForHospitalAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, FrontDesk);
        await using var db = await dbFactory.CreateAsync();
        return await Views(db.WaitlistEntries.AsNoTracking()
                .Where(w => w.Affiliation.HospitalId == hospitalId && w.Status == WaitlistStatus.Waiting)
                .OrderBy(w => w.CreatedAtUtc).ThenBy(w => w.Id).Take(200))
            .ToListAsync();
    }

    /// <summary>A patient booked this doctor, so they no longer need to wait for them anywhere.</summary>
    internal async Task MarkBookedAsync(int patientId, int doctorId)
    {
        try
        {
            await using var db = await dbFactory.CreateAsync();
            var entries = await db.WaitlistEntries.Include(w => w.Affiliation)
                .Where(w => w.PatientId == patientId && w.Status == WaitlistStatus.Waiting
                            && w.Affiliation.DoctorId == doctorId)
                .ToListAsync();
            if (entries.Count == 0) return;
            var now = clock.GetUtcNow().UtcDateTime;
            entries.ForEach(e => e.Close(WaitlistStatus.Booked, now));
            await db.SaveChangesAsync();
            foreach (var hospitalId in entries.Select(e => e.Affiliation.HospitalId).Distinct()) Publish(hospitalId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not close waitlist entries for patient {PatientId}", patientId);
        }
    }

    /// <summary>
    /// Offers newly free places to the people waiting longest. Never throws: it runs after the change
    /// that freed the place, which has already succeeded.
    /// </summary>
    public async Task OfferOpeningsAsync(int affiliationId)
    {
        try
        {
            await OfferAsync(affiliationId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not offer freed places for affiliation {AffiliationId}", affiliationId);
        }
    }

    /// <summary>Closes entries whose dates have all passed.</summary>
    public async Task<int> ExpireStaleAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        // A day of slack covers every time zone: no hospital is more than a day from UTC.
        var yesterday = DateOnly.FromDateTime(now).AddDays(-1);
        await using var db = await dbFactory.CreateAsync(cancellationToken);
        return await db.WaitlistEntries
            .Where(w => w.Status == WaitlistStatus.Waiting && w.LatestDate < yesterday)
            .ExecuteUpdateAsync(s => s
                .SetProperty(w => w.Status, WaitlistStatus.Expired)
                .SetProperty(w => w.ClosedAtUtc, now), cancellationToken);
    }

    private async Task OfferAsync(int affiliationId)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        List<WaitlistEntry> entries;
        var offers = new List<(WaitlistEntry Entry, DateTime SlotUtc)>();
        DoctorAffiliation affiliation;

        await using (var db = await dbFactory.CreateAsync())
        {
            affiliation = await db.Affiliations.AsNoTracking()
                .Include(a => a.Hospital).Include(a => a.Doctor)
                .SingleAsync(a => a.Id == affiliationId);
            var today = availability.Today(affiliation.Hospital.TimeZoneId);
            entries = await db.WaitlistEntries.Include(w => w.Patient)
                .Where(w => w.AffiliationId == affiliationId && w.Status == WaitlistStatus.Waiting && w.LatestDate >= today)
                .OrderBy(w => w.CreatedAtUtc).ThenBy(w => w.Id)
                .ToListAsync();
            if (entries.Count == 0) return;

            var earliest = entries.Min(e => e.EarliestDate);
            var from = earliest > today ? earliest : today;
            var to = entries.Max(e => e.LatestDate);
            var zone = HospitalTime.Zone(affiliation.Hospital.TimeZoneId);
            var seats = (await availability.GetSlotsAsync(affiliationId, from, to))
                .ToDictionary(s => s.StartUtc, s => (s.SeatsLeft, s.EndUtc));
            if (seats.Count == 0) return;

            // A recent offer still holds its place, so the next person is offered something else.
            var holding = entries.Where(e => e.LastOfferedAtUtc > now - OfferHold
                                             && e.LastOfferedSlotUtc is { } held && seats.ContainsKey(held)).ToList();
            foreach (var entry in holding)
            {
                var held = entry.LastOfferedSlotUtc!.Value;
                seats[held] = (seats[held].SeatsLeft - 1, seats[held].EndUtc);
            }

            var patientIds = entries.Select(e => e.PatientId).ToList();
            var busy = (await db.Appointments.AsNoTracking()
                    .Where(a => patientIds.Contains(a.PatientId) && a.IsActive && a.EndUtc > now)
                    .Select(a => new { a.PatientId, a.StartUtc, a.EndUtc }).ToListAsync())
                .ToLookup(a => a.PatientId);

            foreach (var entry in entries.Except(holding))
            {
                var pick = seats
                    .Where(s => s.Value.SeatsLeft > 0 && s.Key != entry.LastOfferedSlotUtc
                                && entry.Covers(HospitalTime.LocalDate(s.Key, zone))
                                && !busy[entry.PatientId].Any(b => b.StartUtc < s.Value.EndUtc && b.EndUtc > s.Key))
                    .OrderBy(s => s.Key)
                    .Select(s => (DateTime?)s.Key).FirstOrDefault();
                if (pick is not { } slot) continue;

                seats[slot] = (seats[slot].SeatsLeft - 1, seats[slot].EndUtc);
                entry.LastOfferedAtUtc = now;
                entry.LastOfferedSlotUtc = slot;
                entry.OffersSent++;
                offers.Add((entry, slot));
            }

            if (offers.Count == 0) return;
            await db.SaveChangesAsync();
        }

        foreach (var (entry, slot) in offers)
        {
            var when = HospitalTime.ToLocal(slot, affiliation.Hospital.TimeZoneId);
            await notifier.SendAsync([entry.Patient.UserId], new Notice(NotificationType.Appointment,
                "A place has opened up",
                $"{affiliation.Doctor.FullName} at {affiliation.Hospital.Name} has a free time on {when:ddd d MMM, h:mm tt}. " +
                "No one else on the waitlist hears of it for two hours, but anyone can book it, so book soon if you want it.",
                $"/book/{affiliationId}", entry.Patient.Email));
        }

        Publish(affiliation.HospitalId);
    }

    private void Publish(int hospitalId) =>
        bus.Publish(Topics.Hospital(hospitalId), new RealtimeEvent(RealtimeEventType.WaitlistChanged));

    private static IQueryable<WaitlistView> Views(IQueryable<WaitlistEntry> query) =>
        query.Select(w => new WaitlistView(
            w.Id, w.PatientId, w.Patient.FullName, w.Patient.Phone,
            w.AffiliationId, w.Affiliation.DoctorId, w.Affiliation.Doctor.FullName, w.Affiliation.Hospital.Name,
            w.Affiliation.Department.Name, w.Affiliation.Hospital.TimeZoneId,
            w.EarliestDate, w.LatestDate, w.Status, w.CreatedAtUtc,
            w.LastOfferedAtUtc, w.LastOfferedSlotUtc, w.OffersSent));
}
