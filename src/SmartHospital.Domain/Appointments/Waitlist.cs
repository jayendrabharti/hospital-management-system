using SmartHospital.Domain.Common;
using SmartHospital.Domain.Network;

namespace SmartHospital.Domain.Appointments;

/// <summary>
/// A patient waiting for a place with one doctor at one hospital between two dates. When a place
/// opens up the patient is told; they still choose whether to book it.
/// </summary>
public class WaitlistEntry : Entity
{
    public int PatientId { get; set; }
    public Patient Patient { get; set; } = null!;
    public int AffiliationId { get; set; }
    public DoctorAffiliation Affiliation { get; set; } = null!;
    /// <summary>First and last local dates the patient could come, inclusive.</summary>
    public DateOnly EarliestDate { get; set; }
    public DateOnly LatestDate { get; set; }
    public WaitlistStatus Status { get; set; } = WaitlistStatus.Waiting;
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>The last place offered, so the same place is not offered twice and others get a turn.</summary>
    public DateTime? LastOfferedAtUtc { get; set; }
    public DateTime? LastOfferedSlotUtc { get; set; }
    public int OffersSent { get; set; }
    public DateTime? ClosedAtUtc { get; set; }

    public bool IsActive => Status == WaitlistStatus.Waiting;

    public bool Covers(DateOnly localDate) => localDate >= EarliestDate && localDate <= LatestDate;

    public void Close(WaitlistStatus status, DateTime nowUtc)
    {
        if (!IsActive) return;
        Status = status;
        ClosedAtUtc = nowUtc;
    }
}

/// <summary>One appointment on a doctor's list for the day, as the queue estimate needs it.</summary>
public sealed record QueueVisit(int Id, DateTime StartUtc, int SeatNo, AppointmentStatus Status, DateTime? StartedAtUtc);

/// <param name="PeopleAhead">Patients booked earlier on the same list who have not finished yet.</param>
/// <param name="DelayMinutes">How late the doctor is running, or usually runs.</param>
/// <param name="DelayIsLive">True when the delay comes from today's visits rather than history.</param>
public sealed record QueuePosition(int PeopleAhead, double DelayMinutes, bool DelayIsLive, DateTime ExpectedStartUtc);

/// <summary>Tells a patient on the day roughly when they will be seen. Only counts leave the server.</summary>
public static class QueueRules
{
    public static QueuePosition? Position(
        IReadOnlyCollection<QueueVisit> day, int appointmentId, DateTime nowUtc, double? typicalDelayMinutes)
    {
        var me = day.FirstOrDefault(v => v.Id == appointmentId);
        if (me is null || me.Status is not (AppointmentStatus.Confirmed or AppointmentStatus.CheckedIn)) return null;

        bool Before(QueueVisit v) => v.StartUtc < me.StartUtc || (v.StartUtc == me.StartUtc && v.SeatNo < me.SeatNo);
        var ahead = day.Count(v => v.Id != me.Id && Before(v)
                                   && v.Status is AppointmentStatus.Confirmed or AppointmentStatus.CheckedIn
                                       or AppointmentStatus.InProgress);

        // Live lateness: the most recent visit to start, and anyone checked in and still waiting past their time.
        double? live = null;
        if (day.Where(v => v.StartedAtUtc is not null).MaxBy(v => v.StartedAtUtc) is { } lastStarted)
            live = Math.Max(0, (lastStarted.StartedAtUtc!.Value - lastStarted.StartUtc).TotalMinutes);
        if (day.Where(v => v.Status == AppointmentStatus.CheckedIn && v.StartUtc < nowUtc && v.Id != me.Id)
                .MinBy(v => v.StartUtc) is { } overdue)
            live = Math.Max(live ?? 0, (nowUtc - overdue.StartUtc).TotalMinutes);

        // Whole minutes, so the delay shown and the expected time agree.
        var delay = Math.Round(live ?? Math.Max(0, typicalDelayMinutes ?? 0));
        var expected = me.StartUtc.AddMinutes(delay);
        if (expected < nowUtc) expected = nowUtc;
        return new QueuePosition(ahead, delay, live is not null, expected);
    }
}
