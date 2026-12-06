using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Common;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Inventory;

/// <summary>
/// The only code that changes quantities. Every change writes a ledger line, and batch row versions
/// make concurrent issues retry instead of spending the same units twice. Callers authorise first.
/// </summary>
public class StockLedger(IAppDbContextFactory dbFactory, IRealtimeBus bus, TimeProvider clock)
{
    private const int Attempts = 4;

    internal async Task<Result> ConsumeAtDepartmentAsync(
        int departmentId, int itemId, int quantity, int? appointmentId, string userId)
    {
        int? locationId;
        await using (var db = await dbFactory.CreateAsync())
        {
            locationId = await db.StockLocations.Where(l => l.DepartmentId == departmentId)
                .Select(l => (int?)l.Id).FirstOrDefaultAsync();
        }

        return locationId is null
            ? Result.Fail("This department has no stock location.")
            : await IssueAsync(locationId.Value, itemId, quantity, StockMovementType.Consumption,
                toLocationId: null, appointmentId, userId, note: null);
    }

    /// <summary>Draws stock first-expiry-first-out, optionally into another location.</summary>
    /// <param name="alsoSave">Extra changes that must commit together with the stock movement.</param>
    internal async Task<Result> IssueAsync(
        int fromLocationId, int itemId, int quantity, StockMovementType type, int? toLocationId,
        int? appointmentId, string userId, string? note, Func<IAppDbContext, Task<string?>>? alsoSave = null)
    {
        if (quantity <= 0) return Result.Fail("Quantity must be at least 1.");

        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            await using var db = await dbFactory.CreateAsync();
            var from = await db.StockLocations.Include(l => l.Hospital).FirstOrDefaultAsync(l => l.Id == fromLocationId);
            if (from is null) return Result.Fail("Stock location not found.");

            StockLocation? to = null;
            if (toLocationId is not null)
            {
                to = await db.StockLocations.FirstOrDefaultAsync(l => l.Id == toLocationId && l.HospitalId == from.HospitalId);
                if (to is null) return Result.Fail("Stock can only move within one hospital.");
                if (to.Id == from.Id) return Result.Fail("Choose two different locations.");
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var today = HospitalTime.LocalDate(now, HospitalTime.Zone(from.Hospital.TimeZoneId));
            var batches = await db.StockBatches
                .Where(b => b.LocationId == from.Id && b.ItemId == itemId && b.QuantityOnHand > 0).ToListAsync();
            var plan = StockMath.PlanFefo(batches, quantity, today);
            if (!plan.IsComplete)
            {
                var name = await db.InventoryItems.Where(i => i.Id == itemId).Select(i => i.Name).FirstOrDefaultAsync();
                return Result.Fail($"Only {quantity - plan.Shortfall} usable units of {name} at {from.Name}; {quantity} needed.");
            }

            var destination = to is null
                ? []
                : await db.StockBatches.Where(b => b.LocationId == to.Id && b.ItemId == itemId).ToListAsync();

            foreach (var (batch, take) in plan.Picks)
            {
                batch.QuantityOnHand -= take;
                if (to is not null)
                {
                    var target = destination.FirstOrDefault(b => b.BatchNo == batch.BatchNo && b.ExpiryDate == batch.ExpiryDate);
                    if (target is null)
                    {
                        target = new StockBatch
                        {
                            LocationId = to.Id, ItemId = itemId, BatchNo = batch.BatchNo,
                            ExpiryDate = batch.ExpiryDate, ReceivedAtUtc = now,
                        };
                        destination.Add(target);
                        db.StockBatches.Add(target);
                    }

                    target.QuantityOnHand += take;
                }

                db.StockMovements.Add(new StockMovement
                {
                    HospitalId = from.HospitalId, Type = type, ItemId = itemId, BatchId = batch.Id,
                    FromLocationId = from.Id, ToLocationId = to?.Id, Quantity = take,
                    AppointmentId = appointmentId, UserId = userId, AtUtc = now, Note = note,
                });
            }

            if (alsoSave is not null && await alsoSave(db) is { } refusal) return Result.Fail(refusal);

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException) when (attempt < Attempts)
            {
                continue; // another issue touched the same batches; re-read and re-plan
            }

            Publish(from.HospitalId, itemId, from.DepartmentId, to?.DepartmentId);
            return Result.Ok();
        }

        return Result.Fail("Stock is changing too quickly. Try again.");
    }

    internal void Publish(int hospitalId, int itemId, params int?[] departmentIds)
    {
        var changed = new RealtimeEvent(RealtimeEventType.StockChanged, itemId);
        bus.Publish(Topics.Hospital(hospitalId), changed);
        foreach (var id in departmentIds)
            if (id is { } departmentId)
                bus.Publish(Topics.Department(departmentId), changed);
    }
}
