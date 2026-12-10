using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SmartHospital.Application.Common;
using SmartHospital.Application.Notifications;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Appointments;

/// <summary>
/// Sends one reminder about a day before each confirmed visit, asking the patient to cancel if they can
/// no longer come so the place can go to someone on the waitlist. Visits booked less than a day ahead
/// are not reminded: the confirmation has only just been sent.
/// </summary>
public class ReminderService(
    IAppDbContextFactory dbFactory,
    Notifier notifier,
    TimeProvider clock,
    ILogger<ReminderService> logger)
{
    public static readonly TimeSpan LeadTime = TimeSpan.FromHours(24);

    /// <returns>How many reminders were sent.</returns>
    public async Task<int> SendDueAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var until = now + LeadTime;

        await using var db = await dbFactory.CreateAsync(cancellationToken);
        var due = (await db.Appointments.AsNoTracking()
                .Where(a => a.Status == AppointmentStatus.Confirmed && a.ReminderSentAtUtc == null
                            && !a.NeedsReschedule && a.StartUtc > now && a.StartUtc <= until)
                .Select(a => new
                {
                    a.Id, a.StartUtc, a.CreatedAtUtc, a.Patient.UserId, a.Patient.Email,
                    Doctor = a.Affiliation.Doctor.FullName, Hospital = a.Affiliation.Hospital.Name,
                    a.Affiliation.Hospital.TimeZoneId,
                })
                .ToListAsync(cancellationToken))
            .Where(a => a.StartUtc - a.CreatedAtUtc > LeadTime)
            .ToList();

        var sent = 0;
        foreach (var a in due)
        {
            // Claim the reminder first so a second run, or a second server, cannot send it again.
            var claimed = await db.Appointments
                .Where(x => x.Id == a.Id && x.ReminderSentAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReminderSentAtUtc, now), cancellationToken);
            if (claimed == 0) continue;

            var when = HospitalTime.ToLocal(a.StartUtc, a.TimeZoneId);
            await notifier.SendAsync([a.UserId], new Notice(NotificationType.Appointment,
                "Reminder: your visit is coming up",
                $"You see {a.Doctor} at {a.Hospital} on {when:ddd d MMM, h:mm tt}. If you can no longer come, " +
                "please cancel or move it so someone waiting can have the place.",
                "/my/appointments", a.Email));
            sent++;
        }

        if (sent > 0) logger.LogInformation("Sent {Count} appointment reminders", sent);
        return sent;
    }
}
