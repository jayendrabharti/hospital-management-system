using SmartHospital.Domain.Common;
using SmartHospital.Domain.Network;

namespace SmartHospital.Domain.Appointments;

public static class AppointmentRules
{
    private static readonly Dictionary<AppointmentStatus, AppointmentStatus[]> Allowed = new()
    {
        [AppointmentStatus.Confirmed] =
            [AppointmentStatus.CheckedIn, AppointmentStatus.Cancelled, AppointmentStatus.Rescheduled, AppointmentStatus.NoShow],
        [AppointmentStatus.CheckedIn] =
            [AppointmentStatus.InProgress, AppointmentStatus.Cancelled, AppointmentStatus.NoShow],
        [AppointmentStatus.InProgress] = [AppointmentStatus.Completed],
        [AppointmentStatus.Completed] = [],
        [AppointmentStatus.Cancelled] = [],
        [AppointmentStatus.NoShow] = [],
        [AppointmentStatus.Rescheduled] = [],
    };

    public static bool CanTransition(AppointmentStatus from, AppointmentStatus to) => Allowed[from].Contains(to);

    /// <summary>Whether an appointment in this status still occupies its seat in the slot.</summary>
    public static bool HoldsSeat(AppointmentStatus status) =>
        status is not (AppointmentStatus.Cancelled or AppointmentStatus.Rescheduled or AppointmentStatus.NoShow);

    /// <summary>Time the patient waited past the later of check-in and the booked start.</summary>
    public static TimeSpan? WaitTime(DateTime startUtc, DateTime? checkedInAtUtc, DateTime? startedAtUtc)
    {
        if (startedAtUtc is null) return null;
        var readyAt = checkedInAtUtc is { } checkedIn && checkedIn > startUtc ? checkedIn : startUtc;
        var wait = startedAtUtc.Value - readyAt;
        return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
    }
}

public class Appointment : Entity
{
    public int PatientId { get; set; }
    public Patient Patient { get; set; } = null!;
    public int AffiliationId { get; set; }
    public DoctorAffiliation Affiliation { get; set; } = null!;
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    /// <summary>1..SlotCapacity. Unique per slot among seat-holding appointments, which blocks double-booking.</summary>
    public int SeatNo { get; set; }
    public AppointmentStatus Status { get; private set; } = AppointmentStatus.Confirmed;
    public bool IsActive { get; private set; } = true;
    public string? Reason { get; set; }
    public AppointmentSource Source { get; set; } = AppointmentSource.Patient;
    public string BookedByUserId { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? CheckedInAtUtc { get; private set; }
    public DateTime? StartedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }
    public int? RescheduledFromId { get; set; }
    /// <summary>Set when a schedule change means the doctor can no longer keep this time.</summary>
    public bool NeedsReschedule { get; set; }
    /// <summary>When the day-before reminder went out; null until then.</summary>
    public DateTime? ReminderSentAtUtc { get; set; }
    /// <summary>Optimistic concurrency token so one appointment cannot be changed twice at once.</summary>
    public uint RowVersion { get; set; }

    public Rating? Rating { get; set; }
    public List<AppointmentStatusHistory> History { get; set; } = [];

    /// <summary>Records the first history entry for a newly booked appointment.</summary>
    public void RecordCreated(string userId, DateTime nowUtc, string? note = null)
    {
        CreatedAtUtc = nowUtc;
        History.Add(new AppointmentStatusHistory
        {
            ToStatus = Status, ChangedByUserId = userId, ChangedAtUtc = nowUtc, Note = note,
        });
    }

    public void TransitionTo(AppointmentStatus target, string userId, DateTime nowUtc, string? note = null)
    {
        if (!AppointmentRules.CanTransition(Status, target))
            throw new DomainException($"An appointment that is {Status} cannot become {target}.");

        History.Add(new AppointmentStatusHistory
        {
            FromStatus = Status, ToStatus = target, ChangedByUserId = userId, ChangedAtUtc = nowUtc, Note = note,
        });

        Status = target;
        IsActive = AppointmentRules.HoldsSeat(target);

        switch (target)
        {
            case AppointmentStatus.CheckedIn: CheckedInAtUtc = nowUtc; break;
            case AppointmentStatus.InProgress: StartedAtUtc = nowUtc; break;
            case AppointmentStatus.Completed: CompletedAtUtc = nowUtc; break;
            case AppointmentStatus.Cancelled: CancelledAtUtc = nowUtc; break;
        }
    }
}

public class AppointmentStatusHistory : Entity
{
    public int AppointmentId { get; set; }
    public AppointmentStatus? FromStatus { get; set; }
    public AppointmentStatus ToStatus { get; set; }
    public string ChangedByUserId { get; set; } = "";
    public DateTime ChangedAtUtc { get; set; }
    public string? Note { get; set; }
}

public class Rating : Entity
{
    public int AppointmentId { get; set; }
    public Appointment Appointment { get; set; } = null!;
    public int PatientId { get; set; }
    public int DoctorId { get; set; }
    public int HospitalId { get; set; }
    public int DoctorStars { get; set; }
    public int HospitalStars { get; set; }
    public string? Comment { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
