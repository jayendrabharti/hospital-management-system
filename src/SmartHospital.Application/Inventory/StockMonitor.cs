using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SmartHospital.Application.Common;
using SmartHospital.Application.Notifications;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;
using SmartHospital.Domain.Operations;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Inventory;

public sealed record RebalanceSuggestion(int ItemId, string ItemName, string Unit, RebalanceMove Move);

/// <summary>
/// Compares stock with what departments are expected to need, keeps alerts current and drafts
/// allocation suggestions. It never moves stock: a pharmacist decides.
/// </summary>
public class StockMonitor(
    IAppDbContextFactory dbFactory,
    IRealtimeBus bus,
    Notifier notifier,
    TimeProvider clock,
    ILogger<StockMonitor> logger)
{
    public const int NeedHorizonDays = 7;
    public const int LedgerDays = 28;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Never throws: a stock check must not undo or block the booking that triggered it.</summary>
    public async Task TryEvaluateDepartmentAsync(int departmentId)
    {
        try
        {
            int? hospitalId;
            await using (var db = await dbFactory.CreateAsync())
            {
                hospitalId = await db.Departments.Where(d => d.Id == departmentId)
                    .Select(d => (int?)d.HospitalId).FirstOrDefaultAsync();
            }

            if (hospitalId is { } id) await EvaluateAsync(id, departmentId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Stock check failed for department {DepartmentId}", departmentId);
        }
    }

    public async Task TryEvaluateHospitalAsync(int hospitalId)
    {
        try
        {
            await EvaluateAsync(hospitalId, null);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Stock check failed for hospital {HospitalId}", hospitalId);
        }
    }

    internal async Task EvaluateAsync(int hospitalId, int? departmentId)
    {
        var newCritical = new List<string>();
        var newSuggestions = new List<string>();

        await Gate.WaitAsync();
        try
        {
            await using var db = await dbFactory.CreateAsync();
            if (await LoadStateAsync(db, hospitalId, departmentId) is not { } state) return;
            var (today, now, allPolicies, policies, locations, central, _, _, _) = state;
            var itemIds = policies.Select(p => p.ItemId).Distinct().ToList();

            var found = new List<(int LocationId, int ItemId, AlertCandidate Alert)>();
            var evaluated = new List<(int LocationId, int ItemId)>();

            foreach (var policy in policies)
            {
                var location = locations.FirstOrDefault(l => l.DepartmentId == policy.DepartmentId);
                if (location is null) continue;
                evaluated.Add((location.Id, policy.ItemId));

                var here = state.BatchesAt(location.Id, policy.ItemId);
                var usable = state.Usable(location.Id, policy.ItemId);
                var daily = state.DailyUse(policy);
                var candidates = AlertRules.Evaluate(
                    Snapshot(policy.Item.Name, location.Name, usable, policy.MinLevel, policy.ParLevel,
                        policy.LeadTimeDays, daily, here), today).ToList();

                var need = state.Need(policy);
                var reorder = StockMath.SuggestedReorder(policy.ParLevel, usable, daily * policy.LeadTimeDays);
                var wanted = Math.Max(reorder, need - usable);

                if (need > usable && candidates.All(c => c.Type != AlertType.ProjectedStockout))
                {
                    candidates.Add(new AlertCandidate(AlertType.ProjectedStockout, AlertSeverity.Warning,
                        $"{policy.Item.Name} at {location.Name}: the next {NeedHorizonDays} days are expected to need about {need}, with {usable} usable on hand.",
                        wanted));
                }

                found.AddRange(candidates.Select(c => (location.Id, policy.ItemId, c)));

                var isShort = need > usable
                    || candidates.Any(c => c.Type is AlertType.LowStock or AlertType.ProjectedStockout);
                if (await ReconcileSuggestionAsync(db, hospitalId, policy, isShort ? wanted : 0, need, usable, now))
                    newSuggestions.Add($"{policy.Item.Name} for {policy.Department.Name}");
            }

            foreach (var itemId in itemIds)
            {
                var forItem = allPolicies.Where(p => p.ItemId == itemId).ToList();
                var here = state.BatchesAt(central.Id, itemId);
                var usable = state.Usable(central.Id, itemId);
                var daily = forItem.Sum(state.DailyUse);
                var minimum = forItem.Sum(p => p.MinLevel);
                evaluated.Add((central.Id, itemId));
                found.AddRange(AlertRules.Evaluate(
                        Snapshot(forItem[0].Item.Name, central.Name, usable, minimum, forItem.Sum(p => p.ParLevel),
                            forItem.Max(p => p.LeadTimeDays), daily, here), today)
                    .Select(c => (central.Id, itemId, c)));
            }

            var existing = await db.InventoryAlerts
                .Where(a => a.HospitalId == hospitalId && a.Status != AlertStatus.Resolved
                            && a.Type != AlertType.UnusualConsumption && itemIds.Contains(a.ItemId))
                .ToListAsync();
            existing = existing.Where(a => evaluated.Contains((a.LocationId, a.ItemId))).ToList();

            var added = false;
            foreach (var (locationId, itemId, candidate) in found)
            {
                var alert = existing.FirstOrDefault(a => a.LocationId == locationId && a.ItemId == itemId
                                                         && a.Type == candidate.Type && a.BatchId == candidate.BatchId);
                if (alert is null)
                {
                    alert = new InventoryAlert
                    {
                        HospitalId = hospitalId, LocationId = locationId, ItemId = itemId,
                        Type = candidate.Type, BatchId = candidate.BatchId, CreatedAtUtc = now,
                    };
                    db.InventoryAlerts.Add(alert);
                    added = true;
                    if (candidate.Severity == AlertSeverity.Critical) newCritical.Add(candidate.Message);
                }
                else
                {
                    existing.Remove(alert);
                }

                alert.Severity = candidate.Severity;
                alert.Message = candidate.Message;
                alert.SuggestedQty = candidate.SuggestedQty;
                alert.UpdatedAtUtc = now;
            }

            foreach (var stale in existing)
            {
                stale.Status = AlertStatus.Resolved;
                stale.ResolvedAtUtc = now;
            }

            await db.SaveChangesAsync();
            if (added || existing.Count > 0)
                bus.Publish(Topics.Hospital(hospitalId), new RealtimeEvent(RealtimeEventType.AlertRaised));
            if (newSuggestions.Count > 0)
                bus.Publish(Topics.Hospital(hospitalId), new RealtimeEvent(RealtimeEventType.AllocationRequestChanged));
        }
        finally
        {
            Gate.Release();
        }

        if (newSuggestions.Count > 0)
        {
            await notifier.SendToHospitalRoleAsync(hospitalId, Roles.Pharmacist, new Notice(NotificationType.Inventory,
                "Allocation suggested for review", string.Join(", ", newSuggestions) + ".", "/pharmacy/requests"));
        }

        if (newCritical.Count > 0)
        {
            await notifier.SendToHospitalRoleAsync(hospitalId, Roles.Pharmacist, new Notice(NotificationType.Inventory,
                "Critical stock alert", string.Join(" ", newCritical.Take(3)), "/pharmacy/alerts"));
        }
    }

    /// <summary>
    /// Moves between departments that even out stock of each item: expiring stock to where it will be
    /// used, and surplus to a department the central pharmacy cannot cover. Advice only.
    /// </summary>
    internal async Task<List<RebalanceSuggestion>> PlanRebalancingAsync(int hospitalId)
    {
        await using var db = await dbFactory.CreateAsync();
        if (await LoadStateAsync(db, hospitalId, null) is not { } state) return [];

        var suggestions = new List<RebalanceSuggestion>();
        foreach (var item in state.Policies.GroupBy(p => p.ItemId))
        {
            var positions = new List<DepartmentStockPosition>();
            foreach (var policy in item)
            {
                if (state.Locations.FirstOrDefault(l => l.DepartmentId == policy.DepartmentId) is not { } location) continue;
                var batches = state.BatchesAt(location.Id, policy.ItemId)
                    .Select(b => new BatchSnapshot(b.Id, b.BatchNo, b.ExpiryDate, b.QuantityOnHand));
                positions.Add(new DepartmentStockPosition(location.Id, location.Name,
                    state.Usable(location.Id, policy.ItemId), Math.Max(policy.ParLevel, state.Need(policy)),
                    StockMath.UnitsAtRiskOfExpiry(batches, state.DailyUse(policy), state.Today, AlertRules.ExpiryWindowDays)));
            }

            if (positions.Count < 2) continue;
            var first = item.First().Item;
            suggestions.AddRange(Rebalancer.Plan(positions, state.Usable(state.Central.Id, item.Key))
                .Select(m => new RebalanceSuggestion(item.Key, first.Name, first.Unit, m)));
        }

        return suggestions.OrderBy(s => s.Move.Reason).ThenByDescending(s => s.Move.Quantity).ToList();
    }

    private sealed record StockState(
        DateOnly Today,
        DateTime Now,
        List<DepartmentItemPolicy> AllPolicies,
        List<DepartmentItemPolicy> Policies,
        List<StockLocation> Locations,
        StockLocation Central,
        List<StockBatch> Batches,
        Dictionary<(int DepartmentId, int ItemId), double> Rates,
        Dictionary<int, int> UpcomingByDepartment)
    {
        public List<StockBatch> BatchesAt(int locationId, int itemId) =>
            Batches.Where(b => b.LocationId == locationId && b.ItemId == itemId).ToList();

        public int Usable(int locationId, int itemId) =>
            Batches.Where(b => b.LocationId == locationId && b.ItemId == itemId && !b.IsExpired(Today))
                .Sum(b => b.QuantityOnHand);

        public double DailyUse(DepartmentItemPolicy policy) => Rates.GetValueOrDefault((policy.DepartmentId, policy.ItemId));

        /// <summary>Expected need over the next week: booked visits or the forecast, whichever is larger.</summary>
        public int Need(DepartmentItemPolicy policy) => StockMath.ProjectedNeed(
            UpcomingByDepartment.GetValueOrDefault(policy.DepartmentId) * policy.ExpectedUsePerAppointment,
            DailyUse(policy) * NeedHorizonDays);
    }

    /// <summary>Everything a stock check needs for one hospital, optionally narrowed to one department.</summary>
    private async Task<StockState?> LoadStateAsync(IAppDbContext db, int hospitalId, int? departmentId)
    {
        var timeZoneId = await db.Hospitals.Where(h => h.Id == hospitalId).Select(h => h.TimeZoneId).SingleAsync();
        var now = clock.GetUtcNow().UtcDateTime;
        var today = HospitalTime.LocalDate(now, HospitalTime.Zone(timeZoneId));

        var allPolicies = await db.ItemPolicies.AsNoTracking().Include(p => p.Item).Include(p => p.Department)
            .Where(p => p.Department.HospitalId == hospitalId).ToListAsync();
        var policies = allPolicies.Where(p => departmentId == null || p.DepartmentId == departmentId).ToList();
        if (policies.Count == 0) return null;

        var itemIds = policies.Select(p => p.ItemId).Distinct().ToList();
        var locations = await db.StockLocations.AsNoTracking().Where(l => l.HospitalId == hospitalId).ToListAsync();
        var central = locations.First(l => l.Type == StockLocationType.CentralPharmacy);
        var batches = await db.StockBatches.AsNoTracking()
            .Where(b => b.Location.HospitalId == hospitalId && itemIds.Contains(b.ItemId) && b.QuantityOnHand > 0)
            .ToListAsync();
        var rates = await DailyUseAsync(db, hospitalId, allPolicies.Where(p => itemIds.Contains(p.ItemId)).ToList(),
            locations, today, now);

        var upcoming = await db.Appointments.AsNoTracking()
            .Where(a => a.Affiliation.HospitalId == hospitalId
                        && (a.Status == AppointmentStatus.Confirmed || a.Status == AppointmentStatus.CheckedIn)
                        && a.StartUtc >= now && a.StartUtc < now.AddDays(NeedHorizonDays))
            .GroupBy(a => a.Affiliation.DepartmentId)
            .Select(g => new { DepartmentId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.DepartmentId, x => x.Count);

        return new StockState(today, now, allPolicies, policies, locations, central, batches, rates, upcoming);
    }

    /// <summary>
    /// Expected units per day: the consumption forecast for the coming week when there is one,
    /// otherwise the average of recent ledger entries.
    /// </summary>
    private static async Task<Dictionary<(int DepartmentId, int ItemId), double>> DailyUseAsync(
        IAppDbContext db, int hospitalId, List<DepartmentItemPolicy> policies, List<StockLocation> locations,
        DateOnly today, DateTime now)
    {
        var end = today.AddDays(NeedHorizonDays);
        var forecast = (await db.Forecasts.AsNoTracking()
                .Where(f => f.HospitalId == hospitalId && f.ItemId != null && f.Date >= today && f.Date < end)
                .Select(f => new { f.DepartmentId, ItemId = f.ItemId!.Value, f.Value }).ToListAsync())
            .GroupBy(f => (f.DepartmentId, f.ItemId))
            .ToDictionary(g => g.Key, g => g.Average(x => x.Value));

        var since = now.AddDays(-LedgerDays);
        var recent = (await db.StockMovements.AsNoTracking()
                .Where(m => m.HospitalId == hospitalId && m.Type == StockMovementType.Consumption && m.AtUtc >= since)
                .GroupBy(m => new { m.FromLocationId, m.ItemId })
                .Select(g => new { g.Key.FromLocationId, g.Key.ItemId, Total = g.Sum(m => m.Quantity) })
                .ToListAsync())
            .ToDictionary(x => (x.FromLocationId ?? 0, x.ItemId), x => (double)x.Total / LedgerDays);

        return policies.ToDictionary(
            p => (p.DepartmentId, p.ItemId),
            p => forecast.TryGetValue((p.DepartmentId, p.ItemId), out var value)
                ? value
                : recent.GetValueOrDefault((locations.FirstOrDefault(l => l.DepartmentId == p.DepartmentId)?.Id ?? 0, p.ItemId)));
    }

    /// <returns>True when a new suggestion was drafted.</returns>
    private static async Task<bool> ReconcileSuggestionAsync(
        IAppDbContext db, int hospitalId, DepartmentItemPolicy policy, int quantity, int need, int usable, DateTime now)
    {
        var open = await db.AllocationRequests
            .Where(r => r.DepartmentId == policy.DepartmentId && r.ItemId == policy.ItemId
                        && (r.Status == AllocationStatus.Suggested || r.Status == AllocationStatus.Pending))
            .ToListAsync();
        var suggestion = open.FirstOrDefault(r => r.Source == AllocationSource.System);
        var reason = $"{usable} usable on hand, about {need} expected in the next {NeedHorizonDays} days (par {policy.ParLevel}).";

        if (quantity <= 0)
        {
            if (suggestion is not null) db.AllocationRequests.Remove(suggestion); // never reviewed, no longer relevant
            return false;
        }

        if (suggestion is not null)
        {
            suggestion.RequestedQty = quantity;
            suggestion.SuggestedQty = quantity;
            suggestion.Reason = reason;
            return false;
        }

        // Respect a person's decision: no repeat while a request is open or within a day of a rejection.
        if (open.Count > 0) return false;
        var yesterday = now.AddDays(-1);
        if (await db.AllocationRequests.AnyAsync(r =>
                r.DepartmentId == policy.DepartmentId && r.ItemId == policy.ItemId
                && r.Status == AllocationStatus.Rejected && r.ReviewedAtUtc > yesterday))
            return false;

        db.AllocationRequests.Add(new AllocationRequest
        {
            HospitalId = hospitalId, DepartmentId = policy.DepartmentId, ItemId = policy.ItemId,
            RequestedQty = quantity, SuggestedQty = quantity, Status = AllocationStatus.Suggested,
            Source = AllocationSource.System, Reason = reason, CreatedAtUtc = now,
        });
        return true;
    }

    private static StockSnapshot Snapshot(
        string item, string location, int usable, int min, int par, int leadTime, double daily, List<StockBatch> batches) =>
        new(item, location, usable, min, par, leadTime, daily,
            batches.Select(b => new BatchSnapshot(b.Id, b.BatchNo, b.ExpiryDate, b.QuantityOnHand)).ToList());
}
