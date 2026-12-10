using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Common;
using SmartHospital.Application.Inventory;
using SmartHospital.Application.Notifications;
using SmartHospital.Application.Scheduling;
using SmartHospital.Domain.Appointments;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Network;
using SmartHospital.Domain.Operations;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Appointments;

/// <param name="PatientId">Required when reception books; ignored when a patient books for themselves.</param>
/// <param name="RecommendationRank">1-based position when the slot came from the recommender.</param>
public sealed record BookingRequest(
    int AffiliationId, DateTime StartUtc, string? Reason = null, int? PatientId = null, int? RecommendationRank = null);

public class BookingService(
    IAppDbContextFactory dbFactory,
    AccessGuard access,
    AvailabilityService availability,
    IDbErrorClassifier dbErrors,
    AppointmentEvents events,
    Notifier notifier,
    StockMonitor stockMonitor,
    WaitlistService waitlist,
    AuditService audit,
    TimeProvider clock)
{
    public const int BookingHorizonDays = 60;
    public const string SlotJustFilled = "That slot has just filled up. Please pick another.";

    public async Task<Result<int>> BookAsync(BookingRequest request)
    {
        var user = await access.RequireUserAsync();
        var context = await LoadSlotAsync(request.AffiliationId, request.StartUtc);
        if (!context.Succeeded) return Result.Fail<int>(context.Error!);
        var affiliation = context.Value;

        var byStaff = await access.HasHospitalAccessAsync(affiliation.HospitalId, Roles.Receptionist, Roles.HospitalAdmin);
        int patientId;
        if (byStaff && request.PatientId is { } chosen)
        {
            patientId = chosen;
        }
        else
        {
            if (await access.FindPatientIdAsync() is not { } own)
                return Result.Fail<int>("Complete your patient profile before booking.");
            patientId = own;
            byStaff = false;
        }

        if (request.Reason is { Length: > 500 }) return Result.Fail<int>("Keep the reason under 500 characters.");

        var booked = await SeatAsync(affiliation, request.StartUtc, patientId, replacingId: null, appointment =>
        {
            appointment.Reason = request.Reason?.Trim();
            appointment.Source = byStaff ? AppointmentSource.Reception : AppointmentSource.Patient;
            appointment.BookedByUserId = user.UserId;
        }, user.UserId);
        if (!booked.Succeeded) return booked;

        if (request.RecommendationRank is { } rank)
            await audit.RecordAsync("Recommended slot accepted", nameof(Appointment), booked.Value,
                affiliation.HospitalId, $"Suggestion #{rank}");

        await AnnounceAsync(booked.Value, "Appointment confirmed", "is confirmed");
        await waitlist.MarkBookedAsync(patientId, affiliation.DoctorId);
        await stockMonitor.TryEvaluateDepartmentAsync(affiliation.DepartmentId);
        return booked;
    }

    public async Task<Result<int>> RescheduleAsync(
        int appointmentId, int newAffiliationId, DateTime newStartUtc, int? recommendationRank = null)
    {
        var current = await FindManageableAsync(appointmentId);
        if (current is null) return Result.Fail<int>("Appointment not found.");
        if (!AppointmentRules.CanTransition(current.Status, AppointmentStatus.Rescheduled))
            return Result.Fail<int>($"An appointment that is {current.Status} cannot be rescheduled.");

        var (user, byStaff) = await ActorAsync(current);
        if (!byStaff && current.StartUtc <= clock.GetUtcNow().UtcDateTime)
            return Result.Fail<int>("This appointment time has passed.");
        if (current.AffiliationId == newAffiliationId && current.StartUtc == newStartUtc)
            return Result.Fail<int>("That is the current time. Pick a different slot.");

        var context = await LoadSlotAsync(newAffiliationId, newStartUtc);
        if (!context.Succeeded) return Result.Fail<int>(context.Error!);
        var affiliation = context.Value;
        if (affiliation.DoctorId != current.Affiliation.DoctorId)
            return Result.Fail<int>("To see a different doctor, cancel this appointment and book a new one.");
        if (byStaff && affiliation.HospitalId != current.Affiliation.HospitalId)
            return Result.Fail<int>("Staff can only move appointments within their own hospital.");

        var moved = await SeatAsync(affiliation, newStartUtc, current.PatientId, appointmentId, appointment =>
        {
            appointment.Reason = current.Reason;
            appointment.Source = current.Source;
            appointment.BookedByUserId = user.UserId;
            appointment.RescheduledFromId = appointmentId;
        }, user.UserId);
        if (!moved.Succeeded) return moved;

        if (recommendationRank is { } rank)
            await audit.RecordAsync("Recommended slot accepted", nameof(Appointment), moved.Value,
                affiliation.HospitalId, $"Suggestion #{rank} for a reschedule");

        await events.PublishAsync(appointmentId);
        await AnnounceAsync(moved.Value, "Appointment rescheduled", "has been moved to this time");
        await waitlist.OfferOpeningsAsync(current.AffiliationId);
        await stockMonitor.TryEvaluateDepartmentAsync(affiliation.DepartmentId);
        if (current.Affiliation.DepartmentId != affiliation.DepartmentId)
            await stockMonitor.TryEvaluateDepartmentAsync(current.Affiliation.DepartmentId);
        return moved;
    }

    public async Task<Result> CancelAsync(int appointmentId, string? note = null)
    {
        var current = await FindManageableAsync(appointmentId);
        if (current is null) return Result.Fail("Appointment not found.");
        var (user, byStaff) = await ActorAsync(current);
        var now = clock.GetUtcNow().UtcDateTime;
        if (!byStaff && current.StartUtc <= now) return Result.Fail("This appointment time has passed.");
        if (!AppointmentRules.CanTransition(current.Status, AppointmentStatus.Cancelled))
            return Result.Fail($"An appointment that is {current.Status} cannot be cancelled.");

        await using (var db = await dbFactory.CreateAsync())
        {
            var appointment = await db.Appointments.SingleAsync(a => a.Id == appointmentId);
            appointment.TransitionTo(AppointmentStatus.Cancelled, user.UserId, now, note);
            appointment.NeedsReschedule = false;
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateConcurrencyException) { return Result.Fail("This appointment just changed. Refresh and try again."); }
        }

        await events.PublishAsync(appointmentId);
        await AnnounceAsync(appointmentId, "Appointment cancelled", "has been cancelled");
        await waitlist.OfferOpeningsAsync(current.AffiliationId);
        await stockMonitor.TryEvaluateDepartmentAsync(current.Affiliation.DepartmentId);
        return Result.Ok();
    }

    public async Task<List<AppointmentView>> ListMineAsync()
    {
        if (await access.FindPatientIdAsync() is not { } patientId) return [];
        await using var db = await dbFactory.CreateAsync();
        return await db.Appointments.AsNoTracking().Where(a => a.PatientId == patientId)
            .OrderByDescending(a => a.StartUtc).ToView().ToListAsync();
    }

    /// <summary>One appointment, visible to its patient, its doctor and the hospital's front desk.</summary>
    public async Task<AppointmentView?> GetAsync(int appointmentId)
    {
        var user = await access.RequireUserAsync();
        await using var db = await dbFactory.CreateAsync();
        var view = await db.Appointments.AsNoTracking().Where(a => a.Id == appointmentId).ToView().FirstOrDefaultAsync();
        if (view is null) return null;
        var involved = view.PatientUserId == user.UserId || view.DoctorUserId == user.UserId
            || await access.HasHospitalAccessAsync(view.HospitalId, Roles.Receptionist, Roles.HospitalAdmin);
        return involved ? view : null;
    }

    private async Task<Result<DoctorAffiliation>> LoadSlotAsync(int affiliationId, DateTime startUtc)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (startUtc <= now) return Result.Fail<DoctorAffiliation>("That time has already passed.");
        if (startUtc > now.AddDays(BookingHorizonDays))
            return Result.Fail<DoctorAffiliation>($"Bookings open {BookingHorizonDays} days ahead.");

        await using var db = await dbFactory.CreateAsync();
        var affiliation = await db.Affiliations.AsNoTracking()
            .Include(a => a.Hospital).Include(a => a.Doctor)
            .FirstOrDefaultAsync(a => a.Id == affiliationId && a.IsActive && a.Hospital.Status == HospitalStatus.Approved);
        return affiliation is null
            ? Result.Fail<DoctorAffiliation>("This doctor is not taking bookings there.")
            : Result.Ok(affiliation);
    }

    /// <summary>
    /// Takes the lowest free seat in a slot. The filtered unique index is the real guard: if another
    /// booking wins the seat first, the insert fails and the next free seat is tried. Moving an old
    /// appointment happens in the same SaveChanges, so both succeed or neither does.
    /// </summary>
    private async Task<Result<int>> SeatAsync(
        DoctorAffiliation affiliation, DateTime startUtc, int patientId, int? replacingId,
        Action<Appointment> configure, string userId)
    {
        var date = HospitalTime.LocalDate(startUtc, HospitalTime.Zone(affiliation.Hospital.TimeZoneId));

        for (var attempt = 0; attempt <= affiliation.SlotCapacity; attempt++)
        {
            var slot = (await availability.GetSlotsAsync(affiliation.Id, date, date))
                .FirstOrDefault(s => s.StartUtc == startUtc);
            if (slot is null) return Result.Fail<int>(SlotJustFilled);

            await using var db = await dbFactory.CreateAsync();
            if (!await db.Patients.AnyAsync(p => p.Id == patientId)) return Result.Fail<int>("Patient not found.");
            if (await db.Appointments.AnyAsync(a =>
                    a.PatientId == patientId && a.IsActive && a.Status != AppointmentStatus.Completed
                    && a.Id != replacingId && a.StartUtc < slot.EndUtc && a.EndUtc > slot.StartUtc))
                return Result.Fail<int>("This patient already has an appointment at that time.");

            var taken = await db.Appointments
                .Where(a => a.AffiliationId == affiliation.Id && a.StartUtc == startUtc && a.IsActive)
                .Select(a => a.SeatNo).ToListAsync();
            var seat = Enumerable.Range(1, affiliation.SlotCapacity).Except(taken).FirstOrDefault();
            if (seat == 0) return Result.Fail<int>(SlotJustFilled);

            var now = clock.GetUtcNow().UtcDateTime;
            var appointment = new Appointment
            {
                PatientId = patientId, AffiliationId = affiliation.Id,
                StartUtc = slot.StartUtc, EndUtc = slot.EndUtc, SeatNo = seat,
            };
            configure(appointment);
            appointment.RecordCreated(userId, now);
            db.Appointments.Add(appointment);

            if (replacingId is { } oldId)
            {
                var old = await db.Appointments.SingleAsync(a => a.Id == oldId);
                if (!AppointmentRules.CanTransition(old.Status, AppointmentStatus.Rescheduled))
                    return Result.Fail<int>("This appointment just changed. Refresh and try again.");
                old.TransitionTo(AppointmentStatus.Rescheduled, userId, now);
                old.NeedsReschedule = false;
            }

            try
            {
                await db.SaveChangesAsync();
                return Result.Ok(appointment.Id);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Result.Fail<int>("This appointment just changed. Refresh and try again.");
            }
            catch (DbUpdateException ex) when (dbErrors.IsUniqueViolation(ex))
            {
                // Lost the race for this seat; look again.
            }
        }

        return Result.Fail<int>(SlotJustFilled);
    }

    private async Task<Appointment?> FindManageableAsync(int appointmentId)
    {
        var user = await access.RequireUserAsync();
        await using var db = await dbFactory.CreateAsync();
        var appointment = await db.Appointments.AsNoTracking()
            .Include(a => a.Patient).Include(a => a.Affiliation)
            .FirstOrDefaultAsync(a => a.Id == appointmentId);
        if (appointment is null) return null;
        var allowed = appointment.Patient.UserId == user.UserId
            || await access.HasHospitalAccessAsync(appointment.Affiliation.HospitalId, Roles.Receptionist, Roles.HospitalAdmin);
        return allowed ? appointment : null;
    }

    private async Task<(UserIdentity User, bool ByStaff)> ActorAsync(Appointment appointment)
    {
        var user = await access.RequireUserAsync();
        var byStaff = appointment.Patient.UserId != user.UserId;
        return (user, byStaff);
    }

    private async Task AnnounceAsync(int appointmentId, string title, string verb)
    {
        var view = await events.PublishAsync(appointmentId);
        if (view is null) return;
        var when = $"{view.LocalStart:ddd d MMM, h:mm tt}";
        await notifier.SendAsync([view.PatientUserId], new Notice(NotificationType.Appointment, title,
            $"Your visit with {view.DoctorName} at {view.HospitalName} on {when} {verb}.", "/my/appointments"));
        await notifier.SendAsync([view.DoctorUserId], new Notice(NotificationType.Appointment, title,
            $"{view.PatientName}, {when} at {view.HospitalName}.", "/doctor/schedule"));
    }
}

/// <summary>Pushes an appointment change to every screen that shows it.</summary>
public class AppointmentEvents(IAppDbContextFactory dbFactory, IRealtimeBus bus)
{
    public async Task<AppointmentView?> PublishAsync(int appointmentId)
    {
        await using var db = await dbFactory.CreateAsync();
        var view = await db.Appointments.AsNoTracking().Where(a => a.Id == appointmentId).ToView().FirstOrDefaultAsync();
        if (view is null) return null;

        var topics = new List<string>
        {
            Topics.Hospital(view.HospitalId), Topics.Doctor(view.DoctorId), Topics.Department(view.DepartmentId),
        };
        if (view.PatientUserId is not null) topics.Add(Topics.User(view.PatientUserId));
        foreach (var topic in topics)
        {
            bus.Publish(topic, new RealtimeEvent(RealtimeEventType.AppointmentChanged, view.Id));
            bus.Publish(topic, new RealtimeEvent(RealtimeEventType.SlotAvailabilityChanged, view.AffiliationId));
        }

        return view;
    }
}
