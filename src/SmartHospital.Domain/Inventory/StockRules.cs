using SmartHospital.Domain.Common;

namespace SmartHospital.Domain.Inventory;

public sealed record FefoPick(StockBatch Batch, int Quantity);

public sealed record FefoPlan(IReadOnlyList<FefoPick> Picks, int Shortfall)
{
    public bool IsComplete => Shortfall == 0;
}

public static class StockMath
{
    /// <summary>First-expiry-first-out: which batches to draw from. Expired batches are never issued.</summary>
    public static FefoPlan PlanFefo(IEnumerable<StockBatch> batches, int quantity, DateOnly today)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);

        var picks = new List<FefoPick>();
        var remaining = quantity;
        foreach (var batch in batches.Where(b => b.QuantityOnHand > 0 && !b.IsExpired(today))
                     .OrderBy(b => b.ExpiryDate).ThenBy(b => b.ReceivedAtUtc))
        {
            if (remaining == 0) break;
            var take = Math.Min(batch.QuantityOnHand, remaining);
            picks.Add(new FefoPick(batch, take));
            remaining -= take;
        }

        return new FefoPlan(picks, remaining);
    }

    /// <summary>How many days the stock lasts at the given rate; null when nothing is being used.</summary>
    public static double? DaysOfCover(int onHand, double avgDailyUse) =>
        avgDailyUse <= 0 ? null : onHand / avgDailyUse;

    /// <summary>Quantity that brings stock back to par and covers use while the order is on its way.</summary>
    public static int SuggestedReorder(int parLevel, int onHand, double useDuringLeadTime) =>
        Math.Max(0, parLevel - onHand + (int)Math.Ceiling(Math.Round(Math.Max(0, useDuringLeadTime), 6)));

    /// <summary>
    /// Expected need over a horizon. The consumption forecast already contains the use caused by
    /// appointments, so the two figures are alternative estimates: take the larger, do not add them.
    /// </summary>
    public static int ProjectedNeed(double fromBookedAppointments, double fromForecast) =>
        (int)Math.Ceiling(Math.Round(Math.Max(0, Math.Max(fromBookedAppointments, fromForecast)), 6));
}

public sealed record BatchSnapshot(int BatchId, string BatchNo, DateOnly ExpiryDate, int Quantity);

public sealed record StockSnapshot(
    string ItemName,
    string LocationName,
    int UsableOnHand,
    int MinLevel,
    int ParLevel,
    int LeadTimeDays,
    double AvgDailyUse,
    IReadOnlyList<BatchSnapshot> Batches);

public sealed record AlertCandidate(
    AlertType Type, AlertSeverity Severity, string Message, int? SuggestedQty, int? BatchId = null);

/// <summary>Threshold-based inventory alerts. Every suggested quantity still needs a person to approve it.</summary>
public static class AlertRules
{
    public const int ExpiryWindowDays = 30;

    public static IReadOnlyList<AlertCandidate> Evaluate(StockSnapshot s, DateOnly today)
    {
        var alerts = new List<AlertCandidate>();
        var reorder = StockMath.SuggestedReorder(s.ParLevel, s.UsableOnHand, s.AvgDailyUse * s.LeadTimeDays);

        if (s.UsableOnHand < s.MinLevel)
        {
            alerts.Add(new AlertCandidate(AlertType.LowStock,
                s.UsableOnHand == 0 ? AlertSeverity.Critical : AlertSeverity.Warning,
                $"{s.ItemName} at {s.LocationName}: {s.UsableOnHand} on hand, below the minimum of {s.MinLevel}.",
                reorder));
        }

        if (StockMath.DaysOfCover(s.UsableOnHand, s.AvgDailyUse) is { } cover && cover < s.LeadTimeDays)
        {
            alerts.Add(new AlertCandidate(AlertType.ProjectedStockout,
                cover < 1 ? AlertSeverity.Critical : AlertSeverity.Warning,
                $"{s.ItemName} at {s.LocationName}: about {cover:0.#} days of cover against a {s.LeadTimeDays}-day lead time.",
                reorder));
        }

        // Walk batches in issue order so earlier batches absorb demand before later ones.
        var consumedBefore = 0.0;
        foreach (var batch in s.Batches.Where(b => b.Quantity > 0).OrderBy(b => b.ExpiryDate))
        {
            var daysLeft = batch.ExpiryDate.DayNumber - today.DayNumber;
            if (daysLeft < 0)
            {
                alerts.Add(new AlertCandidate(AlertType.ExpiryRisk, AlertSeverity.Critical,
                    $"{s.ItemName} batch {batch.BatchNo} at {s.LocationName} has expired ({batch.Quantity} units). Record it as wastage.",
                    null, batch.BatchId));
                continue;
            }

            var usable = Math.Max(0, Math.Min(batch.Quantity, s.AvgDailyUse * (daysLeft + 1) - consumedBefore));
            consumedBefore += usable;
            var surplus = (int)Math.Floor(batch.Quantity - usable);
            if (daysLeft <= ExpiryWindowDays && surplus > 0)
            {
                alerts.Add(new AlertCandidate(AlertType.ExpiryRisk, AlertSeverity.Warning,
                    $"{s.ItemName} batch {batch.BatchNo} at {s.LocationName} expires in {daysLeft} days; about {surplus} units may go unused.",
                    null, batch.BatchId));
            }
        }

        return alerts;
    }
}
