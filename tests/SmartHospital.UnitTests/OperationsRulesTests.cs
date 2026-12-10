using SmartHospital.AI.Insights;
using SmartHospital.Application.Ai;
using SmartHospital.Domain.Appointments;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;

namespace SmartHospital.UnitTests;

public class QueueRulesTests
{
    private static readonly DateTime Nine = new(2027, 3, 1, 9, 0, 0, DateTimeKind.Utc);

    private static QueueVisit Visit(int id, int minutesAfterNine, AppointmentStatus status, int? startedLate = null) =>
        new(id, Nine.AddMinutes(minutesAfterNine), 1, status,
            startedLate is { } late ? Nine.AddMinutes(minutesAfterNine + late) : null);

    [Fact]
    public void Counts_unfinished_visits_booked_earlier_and_uses_the_live_delay()
    {
        List<QueueVisit> day =
        [
            Visit(1, 0, AppointmentStatus.Completed, startedLate: 10),
            Visit(2, 20, AppointmentStatus.InProgress, startedLate: 15),
            Visit(3, 40, AppointmentStatus.CheckedIn),
            Visit(4, 60, AppointmentStatus.NoShow),
            Visit(5, 80, AppointmentStatus.Confirmed),
            Visit(6, 100, AppointmentStatus.Confirmed),
        ];

        var position = QueueRules.Position(day, 5, Nine.AddMinutes(36), typicalDelayMinutes: 2)!;

        Assert.Equal(2, position.PeopleAhead); // the visit in progress and the one waiting; not the finished or missed ones
        Assert.True(position.DelayIsLive);
        Assert.Equal(15, position.DelayMinutes);
        Assert.Equal(Nine.AddMinutes(95), position.ExpectedStartUtc);
    }

    [Fact]
    public void Someone_waiting_past_their_time_shows_the_doctor_is_running_later()
    {
        List<QueueVisit> day = [Visit(1, 0, AppointmentStatus.CheckedIn), Visit(2, 20, AppointmentStatus.Confirmed)];

        var position = QueueRules.Position(day, 2, Nine.AddMinutes(30), typicalDelayMinutes: null)!;

        Assert.Equal(30, position.DelayMinutes);
        Assert.Equal(Nine.AddMinutes(50), position.ExpectedStartUtc);
    }

    [Fact]
    public void Without_activity_today_the_usual_delay_is_used_and_the_estimate_is_never_in_the_past()
    {
        List<QueueVisit> day = [Visit(1, 0, AppointmentStatus.Confirmed)];

        var early = QueueRules.Position(day, 1, Nine.AddMinutes(-60), typicalDelayMinutes: 7)!;
        var late = QueueRules.Position(day, 1, Nine.AddMinutes(30), typicalDelayMinutes: 7)!;

        Assert.False(early.DelayIsLive);
        Assert.Equal(Nine.AddMinutes(7), early.ExpectedStartUtc);
        Assert.Equal(Nine.AddMinutes(30), late.ExpectedStartUtc);
    }

    [Fact]
    public void A_visit_that_has_started_or_ended_has_no_queue_position()
    {
        List<QueueVisit> day = [Visit(1, 0, AppointmentStatus.InProgress, startedLate: 0)];
        Assert.Null(QueueRules.Position(day, 1, Nine, null));
    }
}

public class RebalancerTests
{
    private static DepartmentStockPosition Dept(int id, int usable, int target, int atRisk = 0) =>
        new(id, $"Dept {id}", usable, target, atRisk);

    [Fact]
    public void Expiring_stock_moves_to_a_department_short_of_it_even_when_the_centre_has_plenty()
    {
        var moves = Rebalancer.Plan([Dept(1, usable: 30, target: 30, atRisk: 12), Dept(2, usable: 5, target: 20)], centralUsable: 500);

        var move = Assert.Single(moves);
        Assert.Equal((1, 2, 12), (move.FromLocationId, move.ToLocationId, move.Quantity));
        Assert.Equal(RebalanceReason.ExpiringStock, move.Reason);
    }

    [Fact]
    public void Plain_surplus_moves_only_for_what_the_central_pharmacy_cannot_cover()
    {
        var departments = new[] { Dept(1, usable: 50, target: 20), Dept(2, usable: 0, target: 25) };

        Assert.Empty(Rebalancer.Plan(departments, centralUsable: 100));

        var move = Assert.Single(Rebalancer.Plan(departments, centralUsable: 10));
        Assert.Equal(15, move.Quantity);
        Assert.Equal(RebalanceReason.CentralCannotCover, move.Reason);
    }

    [Fact]
    public void Never_takes_more_than_a_department_can_spare_or_moves_stock_to_itself()
    {
        var moves = Rebalancer.Plan(
            [Dept(1, usable: 26, target: 20), Dept(2, usable: 0, target: 10), Dept(3, usable: 0, target: 10, atRisk: 0)],
            centralUsable: 0);

        Assert.Equal(6, moves.Sum(m => m.Quantity));
        Assert.All(moves, m => Assert.NotEqual(m.FromLocationId, m.ToLocationId));
        Assert.All(moves, m => Assert.Equal(1, m.FromLocationId));
    }

    [Fact]
    public void Units_at_risk_follow_issue_order()
    {
        var today = new DateOnly(2027, 3, 1);
        BatchSnapshot[] batches =
        [
            new(1, "SOON", today.AddDays(9), 30), // 10 days at 2 a day uses 20; 10 left over
            new(2, "LATER", today.AddDays(200), 50),
        ];

        Assert.Equal(10, StockMath.UnitsAtRiskOfExpiry(batches, avgDailyUse: 2, today, windowDays: 30));
        Assert.Equal(30, StockMath.UnitsAtRiskOfExpiry(batches, avgDailyUse: 0, today, windowDays: 30));
    }
}

public class BottleneckDetectorTests
{
    private static readonly StockRiskSummary NoStockRisk = new(0, []);

    private static DepartmentLoad Department(double forecast = 20, int booked = 10, int offered = 100,
        double? waitNow = 8, double? waitBefore = 8, int noShows = 1, int closed = 50) =>
        new("Dermatology", forecast, booked, offered, waitNow, waitBefore, noShows, closed);

    [Fact]
    public void A_healthy_hospital_has_nothing_to_report()
    {
        Assert.Empty(BottleneckDetector.Detect([Department()],
            [new DoctorLoad("Dr. A", "Dermatology", 20, 60, 0.6, 200)], NoStockRisk));
    }

    [Theory]
    [InlineData(92, 100, AlertSeverity.Warning)]
    [InlineData(130, 100, AlertSeverity.Critical)]
    [InlineData(12, 0, AlertSeverity.Critical)]
    public void Demand_close_to_or_over_capacity_is_flagged(double forecast, int offered, AlertSeverity expected)
    {
        var found = Assert.Single(BottleneckDetector.Detect([Department(forecast: forecast, offered: offered)], [], NoStockRisk));

        Assert.Equal(BottleneckKind.DemandOverCapacity, found.Kind);
        Assert.Equal(expected, found.Severity);
        Assert.False(found.NamesPerson);
    }

    [Fact]
    public void Rising_waits_frequent_no_shows_and_stock_risk_are_each_reported()
    {
        var found = BottleneckDetector.Detect([Department(waitNow: 21, waitBefore: 12, noShows: 9, closed: 50)], [],
            new StockRiskSummary(1, ["Mupirocin 2%"]));

        Assert.Equal(
            [BottleneckKind.StockRisk, BottleneckKind.RisingWaits, BottleneckKind.FrequentNoShows],
            found.Select(b => b.Kind));
        Assert.Contains("Mupirocin", found[0].Finding);
    }

    [Fact]
    public void Doctor_findings_are_marked_as_naming_a_person()
    {
        var found = BottleneckDetector.Detect([], [
            new DoctorLoad("Dr. Full", "Cardiology", 38, 40, 0.8, 120),
            new DoctorLoad("Dr. Quiet", "Cardiology", 2, 40, 0.1, 120),
        ], NoStockRisk);

        Assert.Equal([BottleneckKind.DoctorFullyBooked, BottleneckKind.UnderusedSessions], found.Select(b => b.Kind));
        Assert.All(found, b => Assert.True(b.NamesPerson));
        Assert.All(found, b => Assert.Equal("Cardiology", b.Area));
    }
}
