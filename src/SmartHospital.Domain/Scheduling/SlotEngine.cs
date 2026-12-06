using SmartHospital.Domain.Common;

namespace SmartHospital.Domain.Scheduling;

public sealed record AvailableSlot(int AffiliationId, DateTime StartUtc, DateTime EndUtc, int SeatsLeft, int Capacity);

public sealed record SlotEngineInput(
    int AffiliationId,
    int SlotMinutes,
    int Capacity,
    TimeZoneInfo TimeZone,
    IReadOnlyCollection<ScheduleTemplate> Templates,
    IReadOnlyCollection<ScheduleException> Exceptions,
    IReadOnlyDictionary<DateTime, int> BookedSeatsByStartUtc,
    DateOnly From,
    DateOnly To,
    DateTime NowUtc);

/// <summary>
/// Computes bookable slots on demand:
/// weekly templates plus extra sessions, minus leave, past times and fully booked slots.
/// </summary>
public static class SlotEngine
{
    public static IReadOnlyList<AvailableSlot> Compute(SlotEngineInput input)
    {
        var result = new List<AvailableSlot>();

        for (var date = input.From; date <= input.To; date = date.AddDays(1))
        {
            foreach (var (startUtc, endUtc) in SessionSlots(date, input))
            {
                if (startUtc <= input.NowUtc) continue;

                var seatsLeft = input.Capacity - input.BookedSeatsByStartUtc.GetValueOrDefault(startUtc);
                if (seatsLeft > 0)
                    result.Add(new AvailableSlot(input.AffiliationId, startUtc, endUtc, seatsLeft, input.Capacity));
            }
        }

        return result;
    }

    /// <summary>Every slot the doctor offers on a local date, regardless of bookings or the current time.</summary>
    public static IReadOnlyList<(DateTime StartUtc, DateTime EndUtc)> SessionSlots(DateOnly date, SlotEngineInput input)
    {
        if (input.SlotMinutes <= 0) return [];

        var exceptions = input.Exceptions.Where(e => e.Date == date).ToList();
        var leave = exceptions.Where(e => e.Type == ScheduleExceptionType.Leave).ToList();
        if (leave.Any(l => l.StartTime is null || l.EndTime is null)) return [];

        var windows = input.Templates
            .Where(t => t.AppliesTo(date))
            .Select(t => (Start: t.StartTime, End: t.EndTime))
            .Concat(exceptions
                .Where(e => e is { Type: ScheduleExceptionType.ExtraSession, StartTime: not null, EndTime: not null })
                .Select(e => (Start: e.StartTime!.Value, End: e.EndTime!.Value)));

        var candidates = new List<(TimeOnly Start, TimeOnly End)>();
        foreach (var window in windows)
        {
            // Work in minutes so a session that ends near midnight cannot wrap around.
            var endMinute = window.End.ToTimeSpan().TotalMinutes;
            for (var minute = window.Start.ToTimeSpan().TotalMinutes;
                 minute + input.SlotMinutes <= endMinute;
                 minute += input.SlotMinutes)
            {
                var start = TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(minute));
                candidates.Add((start, start.AddMinutes(input.SlotMinutes)));
            }
        }

        var slots = new List<(DateTime, DateTime)>();
        TimeOnly? lastEnd = null;
        foreach (var (start, end) in candidates.OrderBy(c => c.Start))
        {
            if (lastEnd is not null && start < lastEnd) continue; // overlapping sessions never offer a doctor twice
            if (leave.Any(l => ScheduleRules.TimesOverlap(start, end, l.StartTime!.Value, l.EndTime!.Value))) continue;
            if (!HospitalTime.TryToUtc(date, start, input.TimeZone, out var startUtc)) continue;

            slots.Add((startUtc, startUtc.AddMinutes(input.SlotMinutes)));
            lastEnd = end;
        }

        return slots;
    }
}
