using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Common;
using SmartHospital.Application.Inventory;
using SmartHospital.Application.Notifications;
using SmartHospital.Domain.Appointments;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;
using SmartHospital.Domain.Operations;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Appointments;

public sealed record DayBoard(
    DateOnly Date, string TimeZoneId, IReadOnlyList<AppointmentView> Appointments, double? AverageWaitMinutes)
{
    public int Count(AppointmentStatus status) => Appointments.Count(a => a.Status == status);
}

public sealed record ItemUse(int ItemId, int Quantity);

/// <summary>The day of the visit: check-in at reception, then start and completion by the doctor.</summary>
public class QueueService(
    IAppDbContextFactory dbFactory,
    AccessGuard access,
    AppointmentEvents events,
    Notifier notifier,
    StockLedger ledger,
    StockMonitor stockMonitor,
    TimeProvider clock)
{
    private static readonly string[] FrontDesk = [Roles.Receptionist, Roles.HospitalAdmin];
    private const int TypicalDelayDays = 90;

    public async Task<DayBoard> GetBoardAsync(int hospitalId, DateOnly? date = null)
    {
        await access.RequireHospitalAsync(hospitalId, FrontDesk);
        await using var db = await dbFactory.CreateAsync();
        var timeZoneId = await db.Hospitals.Where(h => h.Id == hospitalId).Select(h => h.TimeZoneId).SingleAsync();
        var zone = HospitalTime.Zone(timeZoneId);
        var day = date ?? HospitalTime.LocalDate(clock.GetUtcNow().UtcDateTime, zone);
        var (start, end) = HospitalTime.UtcRange(day, day, zone);

        var list = await db.Appointments.AsNoTracking()
            .Where(a => a.Affiliation.HospitalId == hospitalId && a.StartUtc >= start && a.StartUtc < end
                        && a.Status != AppointmentStatus.Rescheduled)
            .OrderBy(a => a.StartUtc).ThenBy(a => a.Id).ToView().ToListAsync();

        return new DayBoard(day, timeZoneId, list, AverageWait(list));
    }

    public async Task<List<AppointmentView>> GetNeedingRescheduleAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, FrontDesk);
        var now = clock.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateAsync();
        return await db.Appointments.AsNoTracking()
            .Where(a => a.Affiliation.HospitalId == hospitalId && a.NeedsReschedule && a.IsActive && a.StartUtc > now)
            .OrderBy(a => a.StartUtc).ToView().ToListAsync();
    }

    /// <summary>The signed-in doctor's visits today, across all their hospitals.</summary>
    public async Task<List<AppointmentView>> GetMyQueueAsync()
    {
        var doctorId = await access.RequireDoctorIdAsync();
        var now = clock.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateAsync();
        var nearby = await db.Appointments.AsNoTracking()
            .Where(a => a.Affiliation.DoctorId == doctorId
                        && a.StartUtc >= now.AddDays(-2) && a.StartUtc < now.AddDays(2)
                        && a.Status != AppointmentStatus.Rescheduled && a.Status != AppointmentStatus.Cancelled)
            .OrderBy(a => a.StartUtc).ToView().ToListAsync();
        return nearby.Where(a => IsToday(a, now) || a.Status == AppointmentStatus.InProgress).ToList();
    }

    /// <summary>
    /// For the signed-in patient's visits today: how many people are ahead on the same list, how late the
    /// doctor is running, and roughly when they will be seen. Other patients appear only as a count.
    /// </summary>
    public async Task<Dictionary<int, QueuePosition>> GetMyQueueStatusAsync()
    {
        if (await access.FindPatientIdAsync() is not { } patientId) return [];
        var now = clock.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateAsync();
        var mine = (await db.Appointments.AsNoTracking()
                .Where(a => a.PatientId == patientId && a.StartUtc >= now.AddHours(-12) && a.StartUtc < now.AddHours(36)
                            && (a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.CheckedIn))
                .Select(a => new { a.Id, a.AffiliationId, a.StartUtc, a.Affiliation.Hospital.TimeZoneId })
                .ToListAsync())
            .Where(a =>
            {
                var zone = HospitalTime.Zone(a.TimeZoneId);
                return HospitalTime.LocalDate(a.StartUtc, zone) == HospitalTime.LocalDate(now, zone);
            })
            .ToList();
        if (mine.Count == 0) return [];

        var result = new Dictionary<int, QueuePosition>();
        var since = now.AddDays(-TypicalDelayDays);
        foreach (var list in mine.GroupBy(a => (a.AffiliationId, a.TimeZoneId)))
        {
            var zone = HospitalTime.Zone(list.Key.TimeZoneId);
            var (dayStart, dayEnd) = HospitalTime.UtcRange(
                HospitalTime.LocalDate(now, zone), HospitalTime.LocalDate(now, zone), zone);
            var day = await db.Appointments.AsNoTracking()
                .Where(a => a.AffiliationId == list.Key.AffiliationId && a.StartUtc >= dayStart && a.StartUtc < dayEnd
                            && a.Status != AppointmentStatus.Rescheduled && a.Status != AppointmentStatus.Cancelled)
                .Select(a => new QueueVisit(a.Id, a.StartUtc, a.SeatNo, a.Status, a.StartedAtUtc))
                .ToListAsync();
            var typical = await db.Appointments.AsNoTracking()
                .Where(a => a.AffiliationId == list.Key.AffiliationId && a.StartedAtUtc != null
                            && a.StartUtc >= since && a.StartUtc < dayStart)
                .Select(a => new { a.StartUtc, a.StartedAtUtc }).ToListAsync();
            double? typicalDelay = typical.Count == 0
                ? null
                : typical.Average(a => Math.Max(0, (a.StartedAtUtc!.Value - a.StartUtc).TotalMinutes));

            foreach (var appointment in list)
                if (QueueRules.Position(day, appointment.Id, now, typicalDelay) is { } position)
                    result[appointment.Id] = position;
        }

        return result;
    }

    /// <summary>Items the visit's department keeps, for logging what was used.</summary>
    public async Task<List<InventoryItem>> GetVisitItemsAsync(int appointmentId)
    {
        var (view, _) = await RequireOwnAsync(appointmentId);
        await using var db = await dbFactory.CreateAsync();
        return await db.ItemPolicies.AsNoTracking().Where(p => p.DepartmentId == view.DepartmentId)
            .Select(p => p.Item).OrderBy(i => i.Category).ThenBy(i => i.Name).ToListAsync();
    }

    public async Task<Result> CheckInAsync(int appointmentId)
    {
        var view = await LoadAsync(appointmentId);
        if (view is null) return Result.Fail("Appointment not found.");
        var user = await access.RequireHospitalAsync(view.HospitalId, FrontDesk);
        if (!IsToday(view, clock.GetUtcNow().UtcDateTime)) return Result.Fail("Patients can only be checked in on the day of the visit.");
        var result = await TransitionAsync(appointmentId, AppointmentStatus.CheckedIn, user.UserId);
        if (result.Succeeded)
            await notifier.SendAsync([view.DoctorUserId], new Notice(NotificationType.Appointment,
                "Patient checked in", $"{view.PatientName} is waiting at {view.HospitalName}.", "/doctor/queue"));
        return result;
    }

    public async Task<Result> MarkNoShowAsync(int appointmentId)
    {
        var view = await LoadAsync(appointmentId);
        if (view is null) return Result.Fail("Appointment not found.");
        var user = await access.RequireUserAsync();
        if (view.DoctorUserId != user.UserId) await access.RequireHospitalAsync(view.HospitalId, FrontDesk);
        if (view.StartUtc > clock.GetUtcNow().UtcDateTime) return Result.Fail("The appointment time has not arrived yet.");
        return await TransitionAsync(appointmentId, AppointmentStatus.NoShow, user.UserId);
    }

    public async Task<Result> StartAsync(int appointmentId)
    {
        var (view, user) = await RequireOwnAsync(appointmentId);
        await using (var db = await dbFactory.CreateAsync())
        {
            if (await db.Appointments.AnyAsync(a =>
                    a.Affiliation.DoctorId == view.DoctorId && a.Status == AppointmentStatus.InProgress))
                return Result.Fail("Complete the visit in progress first.");
        }

        return await TransitionAsync(appointmentId, AppointmentStatus.InProgress, user.UserId);
    }

    /// <summary>Finishes a visit and books any items used out of the department's stock.</summary>
    /// <returns>Warnings for items that could not be deducted; the visit is completed regardless.</returns>
    public async Task<Result<List<string>>> CompleteAsync(int appointmentId, IReadOnlyCollection<ItemUse> itemsUsed)
    {
        var (view, user) = await RequireOwnAsync(appointmentId);
        var done = await TransitionAsync(appointmentId, AppointmentStatus.Completed, user.UserId);
        if (!done.Succeeded) return Result.Fail<List<string>>(done.Error!);

        var warnings = new List<string>();
        foreach (var use in itemsUsed.Where(u => u.Quantity > 0))
        {
            var outcome = await ledger.ConsumeAtDepartmentAsync(
                view.DepartmentId, use.ItemId, use.Quantity, appointmentId, user.UserId);
            if (!outcome.Succeeded) warnings.Add(outcome.Error!);
        }

        await notifier.SendAsync([view.PatientUserId], new Notice(NotificationType.Appointment,
            "How was your visit?", $"Rate your visit with {view.DoctorName} at {view.HospitalName}.",
            $"/my/appointments/{appointmentId}/rate"));
        await stockMonitor.TryEvaluateDepartmentAsync(view.DepartmentId);
        return Result.Ok(warnings);
    }

    public static double? AverageWait(IEnumerable<AppointmentView> appointments)
    {
        var waits = appointments.Select(a => a.WaitTime).Where(w => w is not null).Select(w => w!.Value.TotalMinutes).ToList();
        return waits.Count == 0 ? null : waits.Average();
    }

    private static bool IsToday(AppointmentView view, DateTime nowUtc)
    {
        var zone = HospitalTime.Zone(view.TimeZoneId);
        return HospitalTime.LocalDate(view.StartUtc, zone) == HospitalTime.LocalDate(nowUtc, zone);
    }

    private async Task<(AppointmentView View, UserIdentity User)> RequireOwnAsync(int appointmentId)
    {
        var user = await access.RequireRoleAsync(Roles.Doctor);
        var view = await LoadAsync(appointmentId);
        return view is not null && view.DoctorUserId == user.UserId ? (view, user) : throw new ForbiddenException();
    }

    private async Task<AppointmentView?> LoadAsync(int appointmentId)
    {
        await using var db = await dbFactory.CreateAsync();
        return await db.Appointments.AsNoTracking().Where(a => a.Id == appointmentId).ToView().FirstOrDefaultAsync();
    }

    private async Task<Result> TransitionAsync(int appointmentId, AppointmentStatus target, string userId)
    {
        await using (var db = await dbFactory.CreateAsync())
        {
            var appointment = await db.Appointments.SingleAsync(a => a.Id == appointmentId);
            if (!AppointmentRules.CanTransition(appointment.Status, target))
                return Result.Fail($"An appointment that is {appointment.Status} cannot become {target}.");
            appointment.TransitionTo(target, userId, clock.GetUtcNow().UtcDateTime);
            if (target != AppointmentStatus.CheckedIn) appointment.NeedsReschedule = false;
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateConcurrencyException) { return Result.Fail("This appointment just changed. Refresh and try again."); }
        }

        await events.PublishAsync(appointmentId);
        return Result.Ok();
    }
}
