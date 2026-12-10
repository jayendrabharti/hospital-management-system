using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Ai;
using SmartHospital.Application.Appointments;
using SmartHospital.Application.Common;
using SmartHospital.Application.Notifications;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Network;
using SmartHospital.Domain.Operations;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Scheduling;

public class TemplateInput
{
    public int AffiliationId { get; set; }
    public DayOfWeek Day { get; set; } = DayOfWeek.Monday;
    public TimeOnly Start { get; set; } = new(9, 0);
    public TimeOnly End { get; set; } = new(13, 0);
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
}

public class LeaveInput
{
    public List<int> AffiliationIds { get; set; } = [];
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    /// <summary>Both null for whole days.</summary>
    public TimeOnly? Start { get; set; }
    public TimeOnly? End { get; set; }
    public string? Reason { get; set; }
}

public class ExtraSessionInput
{
    public int AffiliationId { get; set; }
    public DateOnly Date { get; set; }
    public TimeOnly Start { get; set; } = new(17, 0);
    public TimeOnly End { get; set; } = new(19, 0);
    public string? Reason { get; set; }
}

public sealed record AffectedAppointment(
    int AppointmentId, string PatientName, string HospitalName, DateTime StartUtc, string TimeZoneId)
{
    public DateTime LocalStart => HospitalTime.ToLocal(StartUtc, TimeZoneId);
}

public sealed record DiaryAppointment(int Id, DateTime LocalStart, string PatientName, AppointmentStatus Status, bool NeedsReschedule);

public sealed record DiaryEntry(
    DateOnly Date,
    int AffiliationId,
    string HospitalName,
    string DepartmentName,
    IReadOnlyList<(TimeOnly Start, TimeOnly End, bool Extra)> Sessions,
    IReadOnlyList<ScheduleException> Leave,
    IReadOnlyList<DiaryAppointment> Appointments,
    int OfferedSeats);

/// <summary>Weekly sessions, leave and extra sessions. Editable by the doctor or that hospital's admin.</summary>
public class ScheduleService(
    IAppDbContextFactory dbFactory,
    AccessGuard access,
    RecommendationService recommendations,
    WaitlistService waitlist,
    Notifier notifier,
    IRealtimeBus bus,
    TimeProvider clock)
{
    public const int MaxLeaveDays = 60;

    public async Task<List<DoctorAffiliation>> ListMyAffiliationsAsync()
    {
        var doctorId = await access.RequireDoctorIdAsync();
        await using var db = await dbFactory.CreateAsync();
        return await WithSchedule(db.Affiliations.AsNoTracking().Where(a => a.DoctorId == doctorId && a.IsActive))
            .OrderBy(a => a.Hospital.Name).ToListAsync();
    }

    public async Task<DoctorAffiliation> GetAffiliationAsync(int affiliationId)
    {
        await using var db = await dbFactory.CreateAsync();
        return await LoadManagedAsync(db, affiliationId);
    }

    public async Task<Result> AddTemplateAsync(TemplateInput input)
    {
        await using var db = await dbFactory.CreateAsync();
        var affiliation = await LoadManagedAsync(db, input.AffiliationId);

        if (input.End <= input.Start) return Result.Fail("The session must end after it starts.");
        if ((input.End - input.Start).TotalMinutes < affiliation.SlotMinutes)
            return Result.Fail($"The session is shorter than one {affiliation.SlotMinutes}-minute slot.");
        if (input.EffectiveTo < input.EffectiveFrom) return Result.Fail("The end date is before the start date.");

        var template = new ScheduleTemplate
        {
            AffiliationId = affiliation.Id, DayOfWeek = input.Day, StartTime = input.Start, EndTime = input.End,
            EffectiveFrom = input.EffectiveFrom, EffectiveTo = input.EffectiveTo,
        };

        // A doctor cannot be in two places at once, so check every hospital they work at.
        var others = await db.ScheduleTemplates.AsNoTracking()
            .Where(t => t.Affiliation.DoctorId == affiliation.DoctorId)
            .Include(t => t.Affiliation).ThenInclude(a => a.Hospital)
            .ToListAsync();
        if (others.FirstOrDefault(o => ScheduleRules.TemplatesOverlap(o, template)) is { } clash)
            return Result.Fail(
                $"This overlaps a {clash.DayOfWeek} session ({clash.StartTime:HH\\:mm}–{clash.EndTime:HH\\:mm}) at {clash.Affiliation.Hospital.Name}.");

        db.ScheduleTemplates.Add(template);
        await db.SaveChangesAsync();
        Publish(affiliation);
        await waitlist.OfferOpeningsAsync(affiliation.Id);
        return Result.Ok();
    }

    /// <summary>Stops a weekly session after today and flags the bookings it leaves without a slot.</summary>
    public async Task<Result<List<AffectedAppointment>>> EndTemplateAsync(int templateId)
    {
        await using var db = await dbFactory.CreateAsync();
        var affiliationId = await db.ScheduleTemplates.Where(t => t.Id == templateId)
            .Select(t => (int?)t.AffiliationId).FirstOrDefaultAsync();
        if (affiliationId is null) return Result.Fail<List<AffectedAppointment>>("Session not found.");

        var affiliation = await LoadManagedAsync(db, affiliationId.Value);
        var template = affiliation.Templates.Single(t => t.Id == templateId);
        var today = Today(affiliation);
        if (template.EffectiveFrom > today)
        {
            db.ScheduleTemplates.Remove(template);
            affiliation.Templates.Remove(template);
        }
        else
        {
            template.EffectiveTo = today;
        }

        await db.SaveChangesAsync();
        var affected = await RefreshImpactAsync([affiliation.Id]);
        Publish(affiliation);
        return Result.Ok(affected);
    }

    public async Task<Result<List<AffectedAppointment>>> PreviewLeaveAsync(LeaveInput input)
    {
        if (ValidateLeave(input) is { } error) return Result.Fail<List<AffectedAppointment>>(error);

        var affected = new List<AffectedAppointment>();
        await using var db = await dbFactory.CreateAsync();
        foreach (var id in input.AffiliationIds.Distinct())
        {
            var affiliation = await LoadManagedAsync(db, id, tracking: false);
            affiliation.Exceptions.AddRange(LeaveDays(id, input));
            var now = clock.GetUtcNow().UtcDateTime;
            var upcoming = await UpcomingAsync(db, id, now);
            affected.AddRange(upcoming
                .Where(a => !a.NeedsReschedule && !IsStillOffered(affiliation, a.StartUtc))
                .Select(a => ToAffected(affiliation, a)));
        }

        return Result.Ok(affected.OrderBy(a => a.StartUtc).ToList());
    }

    public async Task<Result<List<AffectedAppointment>>> AddLeaveAsync(LeaveInput input)
    {
        if (ValidateLeave(input) is { } error) return Result.Fail<List<AffectedAppointment>>(error);

        var ids = input.AffiliationIds.Distinct().ToList();
        await using var db = await dbFactory.CreateAsync();
        var affiliations = new List<DoctorAffiliation>();
        foreach (var id in ids) affiliations.Add(await LoadManagedAsync(db, id));
        if (ids.Any(id => input.From < Today(affiliations.Single(a => a.Id == id))))
            return Result.Fail<List<AffectedAppointment>>("Leave cannot start in the past.");

        foreach (var id in ids) db.ScheduleExceptions.AddRange(LeaveDays(id, input));
        await db.SaveChangesAsync();

        var affected = await RefreshImpactAsync(ids);
        affiliations.ForEach(Publish);
        return Result.Ok(affected);
    }

    public async Task<Result> AddExtraSessionAsync(ExtraSessionInput input)
    {
        await using var db = await dbFactory.CreateAsync();
        var affiliation = await LoadManagedAsync(db, input.AffiliationId);
        if (input.End <= input.Start) return Result.Fail("The session must end after it starts.");
        if ((input.End - input.Start).TotalMinutes < affiliation.SlotMinutes)
            return Result.Fail($"The session is shorter than one {affiliation.SlotMinutes}-minute slot.");
        if (input.Date < Today(affiliation)) return Result.Fail("Pick today or a later date.");

        var doctorAffiliations = await WithSchedule(
            db.Affiliations.AsNoTracking().Where(a => a.DoctorId == affiliation.DoctorId)).ToListAsync();
        foreach (var other in doctorAffiliations)
        {
            var windows = other.Templates.Where(t => t.AppliesTo(input.Date)).Select(t => (t.StartTime, t.EndTime))
                .Concat(other.Exceptions
                    .Where(e => e.Date == input.Date && e.Type == ScheduleExceptionType.ExtraSession)
                    .Select(e => (e.StartTime!.Value, e.EndTime!.Value)));
            if (windows.Any(w => ScheduleRules.TimesOverlap(w.Item1, w.Item2, input.Start, input.End)))
                return Result.Fail($"This overlaps another session at {other.Hospital.Name} that day.");
        }

        db.ScheduleExceptions.Add(new ScheduleException
        {
            AffiliationId = affiliation.Id, Date = input.Date, StartTime = input.Start, EndTime = input.End,
            Type = ScheduleExceptionType.ExtraSession, Reason = input.Reason?.Trim(),
        });
        await db.SaveChangesAsync();
        await RefreshImpactAsync([affiliation.Id]);
        Publish(affiliation);
        await waitlist.OfferOpeningsAsync(affiliation.Id);
        return Result.Ok();
    }

    public async Task<Result> RemoveExceptionAsync(int exceptionId)
    {
        await using var db = await dbFactory.CreateAsync();
        var affiliationId = await db.ScheduleExceptions.Where(e => e.Id == exceptionId)
            .Select(e => (int?)e.AffiliationId).FirstOrDefaultAsync();
        if (affiliationId is null) return Result.Fail("Entry not found.");

        var affiliation = await LoadManagedAsync(db, affiliationId.Value);
        db.ScheduleExceptions.Remove(affiliation.Exceptions.Single(e => e.Id == exceptionId));
        await db.SaveChangesAsync();
        await RefreshImpactAsync([affiliation.Id]);
        Publish(affiliation);
        await waitlist.OfferOpeningsAsync(affiliation.Id);
        return Result.Ok();
    }

    /// <summary>The signed-in doctor's days across every hospital, in one list.</summary>
    public async Task<List<DiaryEntry>> GetMyDiaryAsync(DateOnly from, DateOnly to)
    {
        var doctorId = await access.RequireDoctorIdAsync();
        await using var db = await dbFactory.CreateAsync();
        var affiliations = await WithSchedule(db.Affiliations.AsNoTracking().Where(a => a.DoctorId == doctorId))
            .ToListAsync();

        var windowStart = from.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var windowEnd = to.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var appointments = await db.Appointments.AsNoTracking()
            .Where(a => a.Affiliation.DoctorId == doctorId && a.IsActive
                        && a.StartUtc >= windowStart && a.StartUtc < windowEnd)
            .Select(a => new { a.Id, a.AffiliationId, a.StartUtc, a.Patient.FullName, a.Status, a.NeedsReschedule })
            .ToListAsync();

        var entries = new List<DiaryEntry>();
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            foreach (var a in affiliations)
            {
                var zone = HospitalTime.Zone(a.Hospital.TimeZoneId);
                var sessions = a.Templates.Where(t => t.AppliesTo(date))
                    .Select(t => (Start: t.StartTime, End: t.EndTime, Extra: false))
                    .Concat(a.Exceptions.Where(e => e.Date == date && e.Type == ScheduleExceptionType.ExtraSession)
                        .Select(e => (Start: e.StartTime!.Value, End: e.EndTime!.Value, Extra: true)))
                    .OrderBy(s => s.Start).ToList();
                var leave = a.Exceptions.Where(e => e.Date == date && e.Type == ScheduleExceptionType.Leave).ToList();
                var booked = appointments
                    .Where(x => x.AffiliationId == a.Id && HospitalTime.LocalDate(x.StartUtc, zone) == date)
                    .OrderBy(x => x.StartUtc)
                    .Select(x => new DiaryAppointment(
                        x.Id, HospitalTime.ToLocal(x.StartUtc, zone), x.FullName, x.Status, x.NeedsReschedule))
                    .ToList();
                if (sessions.Count == 0 && leave.Count == 0 && booked.Count == 0) continue;

                var input = AvailabilityService.EngineInput(a, new Dictionary<DateTime, int>(), date, date, default);
                entries.Add(new DiaryEntry(date, a.Id, a.Hospital.Name, a.Department.Name, sessions, leave, booked,
                    SlotEngine.SessionSlots(date, input).Count * a.SlotCapacity));
            }
        }

        return entries.OrderBy(e => e.Date).ThenBy(e => e.Sessions.Count > 0 ? e.Sessions[0].Start : TimeOnly.MaxValue)
            .ToList();
    }

    /// <summary>Re-checks every upcoming booking against the current schedule and tells newly affected patients.</summary>
    private async Task<List<AffectedAppointment>> RefreshImpactAsync(IReadOnlyCollection<int> affiliationIds)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var flagged = new List<(AffectedAppointment View, string? UserId, string? Email, string Doctor, int HospitalId)>();

        await using (var db = await dbFactory.CreateAsync())
        {
            foreach (var id in affiliationIds)
            {
                var affiliation = await WithSchedule(db.Affiliations.Where(a => a.Id == id))
                    .Include(a => a.Doctor).SingleAsync();
                foreach (var appointment in await UpcomingAsync(db, id, now))
                {
                    var offered = IsStillOffered(affiliation, appointment.StartUtc);
                    if (!offered && !appointment.NeedsReschedule)
                    {
                        flagged.Add((ToAffected(affiliation, appointment), appointment.Patient.UserId,
                            appointment.Patient.Email, affiliation.Doctor.FullName, affiliation.HospitalId));
                    }

                    appointment.NeedsReschedule = !offered;
                }
            }

            await db.SaveChangesAsync();
        }

        foreach (var item in flagged)
        {
            var best = (await recommendations.ForRescheduleAsync(item.View.AppointmentId, 1)).FirstOrDefault();
            var suggestion = best is null
                ? "Please choose another time."
                : $"Suggested alternative: {best.Candidate.LocalStart:ddd d MMM, h:mm tt} at {best.Candidate.HospitalName}.";
            await notifier.SendAsync([item.UserId], new Notice(NotificationType.Schedule,
                "Your appointment needs a new time",
                $"{item.Doctor} is unavailable on {item.View.LocalStart:ddd d MMM, h:mm tt}. {suggestion}",
                $"/my/appointments/{item.View.AppointmentId}/reschedule", item.Email));
        }

        foreach (var group in flagged.GroupBy(f => f.HospitalId))
        {
            await notifier.SendToHospitalRoleAsync(group.Key, Roles.Receptionist, new Notice(NotificationType.Schedule,
                "Appointments need rescheduling",
                $"{group.Count()} booking(s) no longer fit a doctor's schedule.", "/reception/today"));
        }

        return flagged.Select(f => f.View).OrderBy(v => v.StartUtc).ToList();
    }

    private static Task<List<Domain.Appointments.Appointment>> UpcomingAsync(IAppDbContext db, int affiliationId, DateTime now) =>
        db.Appointments.Include(a => a.Patient)
            .Where(a => a.AffiliationId == affiliationId && a.StartUtc > now
                        && (a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.CheckedIn))
            .ToListAsync();

    private static bool IsStillOffered(DoctorAffiliation affiliation, DateTime startUtc)
    {
        var date = HospitalTime.LocalDate(startUtc, HospitalTime.Zone(affiliation.Hospital.TimeZoneId));
        var input = AvailabilityService.EngineInput(affiliation, new Dictionary<DateTime, int>(), date, date, default);
        return SlotEngine.SessionSlots(date, input).Any(s => s.StartUtc == startUtc);
    }

    private static AffectedAppointment ToAffected(DoctorAffiliation affiliation, Domain.Appointments.Appointment a) =>
        new(a.Id, a.Patient.FullName, affiliation.Hospital.Name, a.StartUtc, affiliation.Hospital.TimeZoneId);

    private static string? ValidateLeave(LeaveInput input)
    {
        if (input.AffiliationIds.Count == 0) return "Choose at least one hospital.";
        if (input.To < input.From) return "The end date is before the start date.";
        if (input.To.DayNumber - input.From.DayNumber >= MaxLeaveDays) return $"Add at most {MaxLeaveDays} days at a time.";
        if (input.Start is null != input.End is null) return "Give both a start and an end time, or neither.";
        if (input.End <= input.Start) return "Leave must end after it starts.";
        return null;
    }

    private static IEnumerable<ScheduleException> LeaveDays(int affiliationId, LeaveInput input)
    {
        for (var date = input.From; date <= input.To; date = date.AddDays(1))
        {
            yield return new ScheduleException
            {
                AffiliationId = affiliationId, Date = date, StartTime = input.Start, EndTime = input.End,
                Type = ScheduleExceptionType.Leave, Reason = input.Reason?.Trim(),
            };
        }
    }

    private static IQueryable<DoctorAffiliation> WithSchedule(IQueryable<DoctorAffiliation> query) =>
        query.Include(a => a.Hospital).Include(a => a.Department)
            .Include(a => a.Templates).Include(a => a.Exceptions).AsSplitQuery();

    private async Task<DoctorAffiliation> LoadManagedAsync(IAppDbContext db, int affiliationId, bool tracking = true)
    {
        var query = WithSchedule(db.Affiliations.Where(a => a.Id == affiliationId)).Include(a => a.Doctor).AsQueryable();
        if (!tracking) query = query.AsNoTracking();
        var affiliation = await query.FirstOrDefaultAsync() ?? throw new ForbiddenException();

        var user = await access.RequireUserAsync();
        var ownSchedule = user.IsInRole(Roles.Doctor) && affiliation.Doctor.UserId == user.UserId;
        if (!ownSchedule) await access.RequireHospitalAsync(affiliation.HospitalId, Roles.HospitalAdmin);
        return affiliation;
    }

    private DateOnly Today(DoctorAffiliation affiliation) =>
        HospitalTime.LocalDate(clock.GetUtcNow().UtcDateTime, HospitalTime.Zone(affiliation.Hospital.TimeZoneId));

    private void Publish(DoctorAffiliation affiliation)
    {
        var changed = new RealtimeEvent(RealtimeEventType.SlotAvailabilityChanged, affiliation.Id);
        bus.Publish(Topics.Hospital(affiliation.HospitalId), changed);
        bus.Publish(Topics.Doctor(affiliation.DoctorId), changed);
    }
}
