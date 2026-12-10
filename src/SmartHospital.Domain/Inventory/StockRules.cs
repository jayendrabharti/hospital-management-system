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
    /// For each batch in issue order: days until expiry and the units likely to be left when it expires,
    /// given the expected daily use. Earlier batches absorb demand before later ones. Expired batches are
    /// reported with every unit unused and take no demand.
    /// </summary>
    public static IEnumerable<(BatchSnapshot Batch, int DaysLeft, int Unused)> ExpiryOutlook(
        IEnumerable<BatchSnapshot> batches, double avgDailyUse, DateOnly today)
    {
        var consumedBefore = 0.0;
        foreach (var batch in batches.Where(b => b.Quantity > 0).OrderBy(b => b.ExpiryDate))
        {
            var daysLeft = batch.ExpiryDate.DayNumber - today.DayNumber;
            if (daysLeft < 0)
            {
                yield return (batch, daysLeft, batch.Quantity);
                continue;
            }

            var usable = Math.Max(0, Math.Min(batch.Quantity, avgDailyUse * (daysLeft + 1) - consumedBefore));
            consumedBefore += usable;
            yield return (batch, daysLeft, (int)Math.Floor(batch.Quantity - usable));
        }
    }

    /// <summary>Usable units that will probably expire unused within the window: better used elsewhere.</summary>
    public static int UnitsAtRiskOfExpiry(IEnumerable<BatchSnapshot> batches, double avgDailyUse, DateOnly today, int windowDays) =>
        ExpiryOutlook(batches, avgDailyUse, today).Where(x => x.DaysLeft >= 0 && x.DaysLeft <= windowDays).Sum(x => x.Unused);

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

        foreach (var (batch, daysLeft, unused) in StockMath.ExpiryOutlook(s.Batches, s.AvgDailyUse, today))
        {
            if (daysLeft < 0)
            {
                alerts.Add(new AlertCandidate(AlertType.ExpiryRisk, AlertSeverity.Critical,
                    $"{s.ItemName} batch {batch.BatchNo} at {s.LocationName} has expired ({batch.Quantity} units). Record it as wastage.",
                    null, batch.BatchId));
            }
            else if (daysLeft <= ExpiryWindowDays && unused > 0)
            {
                alerts.Add(new AlertCandidate(AlertType.ExpiryRisk, AlertSeverity.Warning,
                    $"{s.ItemName} batch {batch.BatchNo} at {s.LocationName} expires in {daysLeft} days; about {unused} units may go unused.",
                    null, batch.BatchId));
            }
        }

        return alerts;
    }
}

/// <param name="Target">What the department should hold: the larger of its par level and its expected need.</param>
/// <param name="AtRiskOfExpiry">Units it will probably not use before they expire.</param>
public sealed record DepartmentStockPosition(int LocationId, string Name, int Usable, int Target, int AtRiskOfExpiry);

public enum RebalanceReason { ExpiringStock, CentralCannotCover }

public sealed record RebalanceMove(
    int FromLocationId, string FromName, int ToLocationId, string ToName, int Quantity, RebalanceReason Reason);

/// <summary>
/// Evens out one item between departments. Stock that would expire unused moves first, because it is
/// wasted otherwise. Plain surplus moves only for the part of a shortfall the central pharmacy cannot
/// cover, since topping up from the centre is the normal route. Every move is a suggestion.
/// </summary>
public static class Rebalancer
{
    public static IReadOnlyList<RebalanceMove> Plan(IReadOnlyList<DepartmentStockPosition> departments, int centralUsable)
    {
        var givers = departments
            .Select(d => new Giver(d, Math.Max(Math.Max(0, d.Usable - d.Target), d.AtRiskOfExpiry), d.AtRiskOfExpiry))
            .Where(g => g.Movable > 0).ToList();
        var moves = new List<RebalanceMove>();
        var centralLeft = Math.Max(0, centralUsable);

        foreach (var taker in departments.Where(d => d.Target > d.Usable).OrderByDescending(d => d.Target - d.Usable))
        {
            var need = taker.Target - taker.Usable;

            foreach (var giver in givers.Where(g => g.Position != taker && g.AtRisk > 0).OrderByDescending(g => g.AtRisk))
            {
                var take = Math.Min(need, Math.Min(giver.AtRisk, giver.Movable));
                if (take <= 0) continue;
                giver.Take(take);
                need -= take;
                moves.Add(Move(giver, taker, take, RebalanceReason.ExpiringStock));
                if (need == 0) break;
            }

            var fromCentral = Math.Min(need, centralLeft);
            centralLeft -= fromCentral;
            need -= fromCentral;

            foreach (var giver in givers.Where(g => g.Position != taker && g.Movable > 0).OrderByDescending(g => g.Movable))
            {
                if (need == 0) break;
                var take = Math.Min(need, giver.Movable);
                giver.Take(take);
                need -= take;
                moves.Add(Move(giver, taker, take, RebalanceReason.CentralCannotCover));
            }
        }

        return moves
            .GroupBy(m => (m.FromLocationId, m.ToLocationId))
            .Select(g => g.First() with
            {
                Quantity = g.Sum(m => m.Quantity),
                Reason = g.Any(m => m.Reason == RebalanceReason.ExpiringStock)
                    ? RebalanceReason.ExpiringStock
                    : RebalanceReason.CentralCannotCover,
            })
            .ToList();
    }

    private static RebalanceMove Move(Giver from, DepartmentStockPosition to, int quantity, RebalanceReason reason) =>
        new(from.Position.LocationId, from.Position.Name, to.LocationId, to.Name, quantity, reason);

    private sealed class Giver(DepartmentStockPosition position, int movable, int atRisk)
    {
        public DepartmentStockPosition Position { get; } = position;
        public int Movable { get; private set; } = movable;
        public int AtRisk { get; private set; } = atRisk;

        /// <summary>Transfers issue earliest expiry first, so any move draws down the at-risk units first.</summary>
        public void Take(int quantity)
        {
            Movable -= quantity;
            AtRisk = Math.Max(0, AtRisk - quantity);
        }
    }
}
