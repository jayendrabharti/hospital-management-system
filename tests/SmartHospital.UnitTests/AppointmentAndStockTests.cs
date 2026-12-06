using SmartHospital.Domain.Appointments;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;

namespace SmartHospital.UnitTests;

public class AppointmentRulesTests
{
    private static readonly DateTime Start = new(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_visit_moves_from_confirmed_to_completed()
    {
        var appointment = new Appointment();

        appointment.TransitionTo(AppointmentStatus.CheckedIn, "u", Start);
        appointment.TransitionTo(AppointmentStatus.InProgress, "u", Start.AddMinutes(5));
        appointment.TransitionTo(AppointmentStatus.Completed, "u", Start.AddMinutes(20));

        Assert.True(appointment.IsActive);
        Assert.Equal(3, appointment.History.Count);
        Assert.Equal(Start.AddMinutes(20), appointment.CompletedAtUtc);
    }

    [Theory]
    [InlineData(AppointmentStatus.Cancelled)]
    [InlineData(AppointmentStatus.Rescheduled)]
    [InlineData(AppointmentStatus.NoShow)]
    public void Giving_up_a_visit_frees_the_seat(AppointmentStatus status)
    {
        var appointment = new Appointment();

        appointment.TransitionTo(status, "u", Start);

        Assert.False(appointment.IsActive);
    }

    [Fact]
    public void A_cancelled_visit_cannot_be_revived()
    {
        var appointment = new Appointment();
        appointment.TransitionTo(AppointmentStatus.Cancelled, "u", Start);

        Assert.Throws<DomainException>(() => appointment.TransitionTo(AppointmentStatus.CheckedIn, "u", Start));
    }

    [Fact]
    public void Waiting_is_counted_from_the_booked_time_for_early_arrivals() =>
        Assert.Equal(TimeSpan.FromMinutes(12), AppointmentRules.WaitTime(Start, Start.AddMinutes(-30), Start.AddMinutes(12)));

    [Fact]
    public void Waiting_is_counted_from_arrival_for_late_patients() =>
        Assert.Equal(TimeSpan.FromMinutes(5), AppointmentRules.WaitTime(Start, Start.AddMinutes(10), Start.AddMinutes(15)));

    [Fact]
    public void Starting_early_is_not_negative_waiting() =>
        Assert.Equal(TimeSpan.Zero, AppointmentRules.WaitTime(Start, Start.AddMinutes(-20), Start.AddMinutes(-5)));
}

public class StockMathTests
{
    private static readonly DateOnly Today = new(2026, 6, 1);

    private static StockBatch Batch(string number, int quantity, int expiresInDays) =>
        new() { BatchNo = number, QuantityOnHand = quantity, ExpiryDate = Today.AddDays(expiresInDays) };

    [Fact]
    public void Stock_is_issued_from_the_earliest_expiry_first()
    {
        var plan = StockMath.PlanFefo([Batch("late", 10, 200), Batch("soon", 4, 20)], 6, Today);

        Assert.True(plan.IsComplete);
        Assert.Equal([("soon", 4), ("late", 2)], plan.Picks.Select(p => (p.Batch.BatchNo, p.Quantity)));
    }

    [Fact]
    public void Expired_batches_are_never_issued()
    {
        var plan = StockMath.PlanFefo([Batch("expired", 50, -1), Batch("good", 3, 30)], 5, Today);

        Assert.Equal(2, plan.Shortfall);
        Assert.Equal("good", Assert.Single(plan.Picks).Batch.BatchNo);
    }

    [Fact]
    public void Days_of_cover_is_unknown_without_usage() => Assert.Null(StockMath.DaysOfCover(10, 0));

    [Theory]
    [InlineData(50, 20, 6.0, 36)]
    [InlineData(50, 80, 6.0, 0)]
    public void Reorder_brings_stock_to_par_plus_lead_time_use(int par, int onHand, double leadUse, int expected) =>
        Assert.Equal(expected, StockMath.SuggestedReorder(par, onHand, leadUse));

    [Fact]
    public void Projected_need_takes_the_larger_estimate_rather_than_adding_them() =>
        Assert.Equal(12, StockMath.ProjectedNeed(fromBookedAppointments: 12, fromForecast: 9.4));
}

public class AlertRulesTests
{
    private static readonly DateOnly Today = new(2026, 6, 1);

    private static StockSnapshot Snapshot(int usable, double daily, params BatchSnapshot[] batches) =>
        new("Mupirocin", "Dermatology", usable, MinLevel: 10, ParLevel: 40, LeadTimeDays: 3, daily, batches);

    [Fact]
    public void Healthy_stock_raises_nothing() =>
        Assert.Empty(AlertRules.Evaluate(Snapshot(40, 2, new BatchSnapshot(1, "A", Today.AddDays(200), 40)), Today));

    [Fact]
    public void Stock_below_the_minimum_is_flagged_with_a_suggested_quantity()
    {
        var alert = Assert.Single(AlertRules.Evaluate(Snapshot(8, 1), Today));

        Assert.Equal(AlertType.LowStock, alert.Type);
        Assert.Equal(35, alert.SuggestedQty);
    }

    [Fact]
    public void Running_out_before_a_delivery_could_arrive_is_flagged()
    {
        var alerts = AlertRules.Evaluate(Snapshot(20, 10), Today);

        Assert.Contains(alerts, a => a.Type == AlertType.ProjectedStockout);
    }

    [Fact]
    public void Stock_that_will_expire_unused_is_flagged()
    {
        var alerts = AlertRules.Evaluate(Snapshot(100, 1, new BatchSnapshot(7, "B", Today.AddDays(10), 100)), Today);

        var alert = Assert.Single(alerts);
        Assert.Equal(AlertType.ExpiryRisk, alert.Type);
        Assert.Equal(7, alert.BatchId);
    }

    [Fact]
    public void A_batch_that_will_be_used_before_expiry_is_not_flagged() =>
        Assert.Empty(AlertRules.Evaluate(Snapshot(40, 5, new BatchSnapshot(1, "C", Today.AddDays(10), 40)), Today));

    [Fact]
    public void Expired_stock_is_critical()
    {
        var alerts = AlertRules.Evaluate(Snapshot(40, 2,
            new BatchSnapshot(1, "ok", Today.AddDays(300), 40), new BatchSnapshot(2, "old", Today.AddDays(-2), 6)), Today);

        Assert.Equal(AlertSeverity.Critical, Assert.Single(alerts).Severity);
    }
}
