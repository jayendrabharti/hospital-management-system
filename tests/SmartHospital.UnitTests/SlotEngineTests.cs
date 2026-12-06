using SmartHospital.Domain.Common;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.UnitTests;

public class SlotEngineTests
{
    private static readonly DateOnly Monday = new(2026, 6, 1);

    private static ScheduleTemplate Session(DayOfWeek day, int from, int to) => new()
    {
        DayOfWeek = day, StartTime = new TimeOnly(from, 0), EndTime = new TimeOnly(to, 0),
        EffectiveFrom = new DateOnly(2026, 1, 1),
    };

    private static SlotEngineInput Input(
        IReadOnlyCollection<ScheduleTemplate>? templates = null,
        IReadOnlyCollection<ScheduleException>? exceptions = null,
        Dictionary<DateTime, int>? booked = null,
        int capacity = 1, DateOnly? date = null, DateTime? now = null, string zone = "UTC") =>
        new(1, 30, capacity, HospitalTime.Zone(zone),
            templates ?? [Session(DayOfWeek.Monday, 9, 11)], exceptions ?? [], booked ?? [],
            date ?? Monday, date ?? Monday, now ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    private static DateTime Utc(int hour, int minute = 0) => new(2026, 6, 1, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void A_weekly_session_is_cut_into_slots()
    {
        var slots = SlotEngine.Compute(Input());

        Assert.Equal([Utc(9), Utc(9, 30), Utc(10), Utc(10, 30)], slots.Select(s => s.StartUtc));
        Assert.All(slots, s => Assert.Equal(1, s.SeatsLeft));
    }

    [Fact]
    public void A_session_outside_its_effective_dates_offers_nothing()
    {
        var ended = Session(DayOfWeek.Monday, 9, 11);
        ended.EffectiveTo = Monday.AddDays(-1);

        Assert.Empty(SlotEngine.Compute(Input([ended])));
    }

    [Fact]
    public void Whole_day_leave_removes_the_day()
    {
        var leave = new ScheduleException { Date = Monday, Type = ScheduleExceptionType.Leave };

        Assert.Empty(SlotEngine.Compute(Input(exceptions: [leave])));
    }

    [Fact]
    public void Partial_leave_removes_only_the_overlapping_slots()
    {
        var leave = new ScheduleException
        {
            Date = Monday, Type = ScheduleExceptionType.Leave, StartTime = new TimeOnly(9, 15), EndTime = new TimeOnly(10, 0),
        };

        var slots = SlotEngine.Compute(Input(exceptions: [leave]));

        Assert.Equal([Utc(10), Utc(10, 30)], slots.Select(s => s.StartUtc));
    }

    [Fact]
    public void An_extra_session_adds_slots_without_offering_the_same_time_twice()
    {
        var extra = new ScheduleException
        {
            Date = Monday, Type = ScheduleExceptionType.ExtraSession,
            StartTime = new TimeOnly(10, 0), EndTime = new TimeOnly(12, 0),
        };

        var slots = SlotEngine.Compute(Input(exceptions: [extra]));

        Assert.Equal(6, slots.Count);
        Assert.Equal(slots.Count, slots.Select(s => s.StartUtc).Distinct().Count());
    }

    [Fact]
    public void Past_slots_are_not_offered()
    {
        var slots = SlotEngine.Compute(Input(now: Utc(9, 45)));

        Assert.Equal([Utc(10), Utc(10, 30)], slots.Select(s => s.StartUtc));
    }

    [Fact]
    public void Bookings_reduce_seats_and_full_slots_disappear()
    {
        var booked = new Dictionary<DateTime, int> { [Utc(9)] = 2, [Utc(9, 30)] = 1 };

        var slots = SlotEngine.Compute(Input(booked: booked, capacity: 2));

        Assert.DoesNotContain(slots, s => s.StartUtc == Utc(9));
        Assert.Equal(1, slots.Single(s => s.StartUtc == Utc(9, 30)).SeatsLeft);
        Assert.Equal(2, slots.Single(s => s.StartUtc == Utc(10)).SeatsLeft);
    }

    [Fact]
    public void Local_session_times_are_converted_to_utc()
    {
        var slots = SlotEngine.Compute(Input(zone: "Asia/Kolkata"));

        Assert.Equal(Utc(3, 30), slots[0].StartUtc);
    }

    [Fact]
    public void Times_skipped_by_a_daylight_saving_change_are_not_offered()
    {
        var springForward = new DateOnly(2026, 3, 8); // a Sunday: 02:00 to 03:00 does not exist in New York

        var slots = SlotEngine.Compute(Input([Session(DayOfWeek.Sunday, 1, 4)], date: springForward, zone: "America/New_York"));

        Assert.Equal(4, slots.Count);
    }

    [Fact]
    public void A_session_ending_at_midnight_does_not_wrap_around()
    {
        var late = Session(DayOfWeek.Monday, 23, 23);
        late.EndTime = new TimeOnly(23, 59);

        Assert.Single(SlotEngine.Compute(Input([late])));
    }
}

public class ScheduleRulesTests
{
    private static ScheduleTemplate Template(DayOfWeek day, int from, int to, DateOnly? effectiveFrom = null, DateOnly? effectiveTo = null) =>
        new()
        {
            DayOfWeek = day, StartTime = new TimeOnly(from, 0), EndTime = new TimeOnly(to, 0),
            EffectiveFrom = effectiveFrom ?? new DateOnly(2026, 1, 1), EffectiveTo = effectiveTo,
        };

    [Fact]
    public void Sessions_that_share_time_on_the_same_day_overlap() =>
        Assert.True(ScheduleRules.TemplatesOverlap(Template(DayOfWeek.Monday, 9, 12), Template(DayOfWeek.Monday, 11, 14)));

    [Fact]
    public void Back_to_back_sessions_do_not_overlap() =>
        Assert.False(ScheduleRules.TemplatesOverlap(Template(DayOfWeek.Monday, 9, 12), Template(DayOfWeek.Monday, 12, 14)));

    [Fact]
    public void Sessions_in_separate_date_ranges_do_not_overlap() =>
        Assert.False(ScheduleRules.TemplatesOverlap(
            Template(DayOfWeek.Monday, 9, 12, new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1)),
            Template(DayOfWeek.Monday, 9, 12, new DateOnly(2026, 3, 1))));
}
