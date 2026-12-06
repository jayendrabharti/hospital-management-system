using SmartHospital.Domain.Common;
using SmartHospital.Domain.Network;

namespace SmartHospital.Domain.Scheduling;

/// <summary>A weekly recurring consultation session, in the hospital's local time.</summary>
public class ScheduleTemplate : Entity
{
    public int AffiliationId { get; set; }
    public DoctorAffiliation Affiliation { get; set; } = null!;
    public DayOfWeek DayOfWeek { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }

    public bool AppliesTo(DateOnly date) =>
        date.DayOfWeek == DayOfWeek && date >= EffectiveFrom && (EffectiveTo is null || date <= EffectiveTo);
}

/// <summary>A one-off change to a day: leave (whole day when times are null) or an extra session.</summary>
public class ScheduleException : Entity
{
    public int AffiliationId { get; set; }
    public DoctorAffiliation Affiliation { get; set; } = null!;
    public DateOnly Date { get; set; }
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }
    public ScheduleExceptionType Type { get; set; }
    public string? Reason { get; set; }
}

public static class ScheduleRules
{
    public static bool TimesOverlap(TimeOnly aStart, TimeOnly aEnd, TimeOnly bStart, TimeOnly bEnd) =>
        aStart < bEnd && bStart < aEnd;

    public static bool DateRangesOverlap(DateOnly aFrom, DateOnly? aTo, DateOnly bFrom, DateOnly? bTo) =>
        aFrom <= (bTo ?? DateOnly.MaxValue) && bFrom <= (aTo ?? DateOnly.MaxValue);

    /// <summary>True when two weekly sessions would ever need the same person at the same time.</summary>
    public static bool TemplatesOverlap(ScheduleTemplate a, ScheduleTemplate b) =>
        a.DayOfWeek == b.DayOfWeek
        && TimesOverlap(a.StartTime, a.EndTime, b.StartTime, b.EndTime)
        && DateRangesOverlap(a.EffectiveFrom, a.EffectiveTo, b.EffectiveFrom, b.EffectiveTo);
}
