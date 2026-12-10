using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Common;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Inventory;

public sealed record StockLine(
    int LocationId, string LocationName, StockLocationType LocationType, int? DepartmentId,
    int ItemId, string ItemName, ItemCategory Category, string Unit,
    int Usable, int Expired, DateOnly? NearestExpiry,
    int? MinLevel, int? ParLevel, double AvgDailyUse)
{
    public double? DaysOfCover => StockMath.DaysOfCover(Usable, AvgDailyUse);
    public bool BelowMinimum => MinLevel is { } min && Usable < min;
}

public class ReceiptInput
{
    public int ItemId { get; set; }
    public string BatchNo { get; set; } = "";
    public DateOnly ExpiryDate { get; set; }
    public int Quantity { get; set; }
    public string? Note { get; set; }
}

public class PolicyInput
{
    public int Id { get; set; }
    public int DepartmentId { get; set; }
    public int ItemId { get; set; }
    public int MinLevel { get; set; }
    public int ParLevel { get; set; }
    public double ExpectedUsePerAppointment { get; set; }
    public int LeadTimeDays { get; set; } = 3;
}

public class ItemInput
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? GenericName { get; set; }
    public ItemCategory Category { get; set; } = ItemCategory.Ointment;
    public string Unit { get; set; } = "tube";
    public string? Strength { get; set; }
    public bool IsActive { get; set; } = true;
}

public class ReceiptValidator : AbstractValidator<ReceiptInput>
{
    public ReceiptValidator()
    {
        RuleFor(x => x.ItemId).GreaterThan(0).WithMessage("Choose an item.");
        RuleFor(x => x.BatchNo).NotEmpty().MaximumLength(50).WithName("Batch number");
        RuleFor(x => x.Quantity).InclusiveBetween(1, 1_000_000);
        RuleFor(x => x.Note).MaximumLength(300);
    }
}

public class PolicyValidator : AbstractValidator<PolicyInput>
{
    public PolicyValidator()
    {
        RuleFor(x => x.DepartmentId).GreaterThan(0).WithMessage("Choose a department.");
        RuleFor(x => x.ItemId).GreaterThan(0).WithMessage("Choose an item.");
        RuleFor(x => x.MinLevel).GreaterThanOrEqualTo(0).WithName("Minimum level");
        RuleFor(x => x.ParLevel).GreaterThanOrEqualTo(x => x.MinLevel).WithMessage("Par level cannot be below the minimum.");
        RuleFor(x => x.ExpectedUsePerAppointment).InclusiveBetween(0, 100).WithName("Use per appointment");
        RuleFor(x => x.LeadTimeDays).InclusiveBetween(1, 60).WithName("Lead time");
    }
}

public class ItemValidator : AbstractValidator<ItemInput>
{
    public ItemValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.GenericName).MaximumLength(150);
        RuleFor(x => x.Unit).NotEmpty().MaximumLength(30);
        RuleFor(x => x.Strength).MaximumLength(50);
    }
}

/// <summary>The network-wide item catalogue, maintained by the platform admin.</summary>
public class CatalogService(IAppDbContextFactory dbFactory, AccessGuard access)
{
    public async Task<List<InventoryItem>> ListAsync(bool includeInactive = false)
    {
        await access.RequireUserAsync();
        await using var db = await dbFactory.CreateAsync();
        return await db.InventoryItems.AsNoTracking().Where(i => includeInactive || i.IsActive)
            .OrderBy(i => i.Category).ThenBy(i => i.Name).ToListAsync();
    }

    public async Task<Result> SaveAsync(ItemInput input)
    {
        await access.RequireRoleAsync(Roles.PlatformAdmin);
        if (new ItemValidator().ErrorFor(input) is { } error) return Result.Fail(error);

        var name = input.Name.Trim();
        await using var db = await dbFactory.CreateAsync();
        if (await db.InventoryItems.AnyAsync(i => i.Name == name && i.Strength == input.Strength && i.Id != input.Id))
            return Result.Fail("That item is already in the catalogue.");

        var item = input.Id == 0 ? new InventoryItem() : await db.InventoryItems.FindAsync(input.Id);
        if (item is null) return Result.Fail("Item not found.");
        item.Name = name;
        item.GenericName = input.GenericName?.Trim();
        item.Category = input.Category;
        item.Unit = input.Unit.Trim();
        item.Strength = input.Strength?.Trim();
        item.IsActive = input.IsActive;
        if (input.Id == 0) db.InventoryItems.Add(item);
        await db.SaveChangesAsync();
        return Result.Ok();
    }
}

/// <summary>Pharmacy operations for one hospital. Pharmacists change stock; hospital admins may look.</summary>
public class StockService(
    IAppDbContextFactory dbFactory,
    AccessGuard access,
    StockLedger ledger,
    StockMonitor monitor,
    AuditService audit,
    TimeProvider clock)
{
    private static readonly string[] Viewers = [Roles.Pharmacist, Roles.HospitalAdmin];

    public async Task<List<StockLocation>> ListLocationsAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Viewers);
        await using var db = await dbFactory.CreateAsync();
        return await db.StockLocations.AsNoTracking().Where(l => l.HospitalId == hospitalId)
            .OrderBy(l => l.Type).ThenBy(l => l.Name).ToListAsync();
    }

    public async Task<List<StockLine>> GetOverviewAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Viewers);
        await using var db = await dbFactory.CreateAsync();
        var timeZoneId = await db.Hospitals.Where(h => h.Id == hospitalId).Select(h => h.TimeZoneId).SingleAsync();
        var now = clock.GetUtcNow().UtcDateTime;
        var today = HospitalTime.LocalDate(now, HospitalTime.Zone(timeZoneId));

        var locations = await db.StockLocations.AsNoTracking().Where(l => l.HospitalId == hospitalId).ToListAsync();
        var batches = await db.StockBatches.AsNoTracking().Include(b => b.Item)
            .Where(b => b.Location.HospitalId == hospitalId && b.QuantityOnHand > 0).ToListAsync();
        var policies = await db.ItemPolicies.AsNoTracking().Include(p => p.Item)
            .Where(p => p.Department.HospitalId == hospitalId).ToListAsync();
        var since = now.AddDays(-StockMonitor.LedgerDays);
        var used = (await db.StockMovements.AsNoTracking()
                .Where(m => m.HospitalId == hospitalId && m.Type == StockMovementType.Consumption && m.AtUtc >= since)
                .GroupBy(m => new { m.FromLocationId, m.ItemId })
                .Select(g => new { g.Key.FromLocationId, g.Key.ItemId, Total = g.Sum(m => m.Quantity) })
                .ToListAsync())
            .ToDictionary(x => (x.FromLocationId ?? 0, x.ItemId), x => (double)x.Total / StockMonitor.LedgerDays);

        var lines = new List<StockLine>();
        foreach (var location in locations)
        {
            var itemIds = batches.Where(b => b.LocationId == location.Id).Select(b => b.ItemId)
                .Concat(policies.Where(p => p.DepartmentId == location.DepartmentId).Select(p => p.ItemId))
                .Distinct();
            foreach (var itemId in itemIds)
            {
                var here = batches.Where(b => b.LocationId == location.Id && b.ItemId == itemId).ToList();
                var policy = policies.FirstOrDefault(p => p.DepartmentId == location.DepartmentId && p.ItemId == itemId);
                var item = here.FirstOrDefault()?.Item ?? policy!.Item;
                var usable = here.Where(b => !b.IsExpired(today)).ToList();
                lines.Add(new StockLine(
                    location.Id, location.Name, location.Type, location.DepartmentId,
                    itemId, item.Name, item.Category, item.Unit,
                    usable.Sum(b => b.QuantityOnHand),
                    here.Where(b => b.IsExpired(today)).Sum(b => b.QuantityOnHand),
                    usable.Count == 0 ? null : usable.Min(b => b.ExpiryDate),
                    policy?.MinLevel, policy?.ParLevel,
                    used.GetValueOrDefault((location.Id, itemId))));
            }
        }

        return lines.OrderBy(l => l.LocationType).ThenBy(l => l.LocationName).ThenBy(l => l.ItemName).ToList();
    }

    public async Task<List<StockBatch>> GetBatchesAsync(int hospitalId, int locationId, int itemId)
    {
        await access.RequireHospitalAsync(hospitalId, Viewers);
        await using var db = await dbFactory.CreateAsync();
        return await db.StockBatches.AsNoTracking()
            .Where(b => b.Location.HospitalId == hospitalId && b.LocationId == locationId && b.ItemId == itemId
                        && b.QuantityOnHand > 0)
            .OrderBy(b => b.ExpiryDate).ToListAsync();
    }

    public async Task<List<StockMovement>> GetLedgerAsync(int hospitalId, int take = 200)
    {
        await access.RequireHospitalAsync(hospitalId, Viewers);
        await using var db = await dbFactory.CreateAsync();
        return await db.StockMovements.AsNoTracking()
            .Include(m => m.Item).Include(m => m.FromLocation).Include(m => m.ToLocation)
            .Where(m => m.HospitalId == hospitalId)
            .OrderByDescending(m => m.AtUtc).ThenByDescending(m => m.Id).Take(take).ToListAsync();
    }

    /// <summary>Books a delivery into the central pharmacy.</summary>
    public async Task<Result> ReceiveAsync(int hospitalId, ReceiptInput input)
    {
        var user = await access.RequireHospitalAsync(hospitalId, Roles.Pharmacist);
        if (new ReceiptValidator().ErrorFor(input) is { } error) return Result.Fail(error);

        var now = clock.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateAsync();
        var central = await db.StockLocations.Include(l => l.Hospital)
            .FirstAsync(l => l.HospitalId == hospitalId && l.Type == StockLocationType.CentralPharmacy);
        if (input.ExpiryDate <= HospitalTime.LocalDate(now, HospitalTime.Zone(central.Hospital.TimeZoneId)))
            return Result.Fail("The expiry date must be in the future.");
        if (!await db.InventoryItems.AnyAsync(i => i.Id == input.ItemId && i.IsActive))
            return Result.Fail("That item is not available.");

        var batchNo = input.BatchNo.Trim();
        var batch = await db.StockBatches.FirstOrDefaultAsync(b =>
            b.LocationId == central.Id && b.ItemId == input.ItemId && b.BatchNo == batchNo);
        if (batch is not null && batch.ExpiryDate != input.ExpiryDate)
            return Result.Fail($"Batch {batchNo} is already recorded with expiry {batch.ExpiryDate:d MMM yyyy}.");
        if (batch is null)
        {
            batch = new StockBatch
            {
                LocationId = central.Id, ItemId = input.ItemId, BatchNo = batchNo,
                ExpiryDate = input.ExpiryDate, ReceivedAtUtc = now,
            };
            db.StockBatches.Add(batch);
        }

        batch.QuantityOnHand += input.Quantity;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.SaveChangesAsync();
            db.StockMovements.Add(new StockMovement
            {
                HospitalId = hospitalId, Type = StockMovementType.Receipt, ItemId = input.ItemId, BatchId = batch.Id,
                ToLocationId = central.Id, Quantity = input.Quantity, UserId = user.UserId, AtUtc = now,
                Note = input.Note?.Trim(),
            });
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (DbUpdateException)
        {
            return Result.Fail("This batch just changed. Refresh and try again.");
        }

        ledger.Publish(hospitalId, input.ItemId);
        await monitor.TryEvaluateHospitalAsync(hospitalId);
        return Result.Ok();
    }

    public async Task<Result> TransferAsync(int hospitalId, int fromLocationId, int toLocationId, int itemId, int quantity)
    {
        var user = await access.RequireHospitalAsync(hospitalId, Roles.Pharmacist);
        return await MoveAsync(hospitalId, fromLocationId, itemId, quantity, StockMovementType.Transfer,
            toLocationId, user.UserId, null);
    }

    /// <summary>Suggested moves between departments to even out stock and use expiring batches in time.</summary>
    public async Task<List<RebalanceSuggestion>> GetRebalancingAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Viewers);
        return await monitor.PlanRebalancingAsync(hospitalId);
    }

    /// <summary>
    /// Carries out a rebalancing move, possibly with a quantity the pharmacist changed. Both locations must be
    /// departments: this is for evening out, not for drawing on the central pharmacy.
    /// </summary>
    public async Task<Result> RebalanceAsync(
        int hospitalId, int fromLocationId, int toLocationId, int itemId, int quantity, int? suggestedQuantity)
    {
        var user = await access.RequireHospitalAsync(hospitalId, Roles.Pharmacist);
        await using (var db = await dbFactory.CreateAsync())
        {
            var departments = await db.StockLocations.CountAsync(l => (l.Id == fromLocationId || l.Id == toLocationId)
                && l.HospitalId == hospitalId && l.Type == StockLocationType.Department);
            if (departments != 2 || fromLocationId == toLocationId) return Result.Fail("Choose two departments of this hospital.");
        }

        var moved = await MoveAsync(hospitalId, fromLocationId, itemId, quantity, StockMovementType.Transfer,
            toLocationId, user.UserId, "Rebalancing between departments");
        if (!moved.Succeeded) return moved;

        var action = suggestedQuantity is null ? "Stock rebalanced"
            : suggestedQuantity == quantity ? "Rebalancing suggestion accepted" : "Rebalancing suggestion overridden";
        await audit.RecordAsync(action, nameof(StockLocation), toLocationId, hospitalId,
            suggestedQuantity is null ? $"{quantity} units" : $"Suggested {suggestedQuantity}, moved {quantity}");
        return moved;
    }

    public async Task<Result> ConsumeAsync(int hospitalId, int locationId, int itemId, int quantity, string? note)
    {
        var user = await access.RequireHospitalAsync(hospitalId, Roles.Pharmacist);
        return await MoveAsync(hospitalId, locationId, itemId, quantity, StockMovementType.Consumption,
            null, user.UserId, note);
    }

    public Task<Result> WasteAsync(int hospitalId, int batchId, int quantity, string note) =>
        ChangeBatchAsync(hospitalId, batchId, StockMovementType.Wastage, note, current =>
            quantity <= 0 || quantity > current ? (null, $"Enter between 1 and {current} units.") : (current - quantity, null));

    public Task<Result> AdjustAsync(int hospitalId, int batchId, int countedQuantity, string note) =>
        ChangeBatchAsync(hospitalId, batchId, StockMovementType.Adjustment, note, current =>
            countedQuantity < 0 ? (null, "A count cannot be negative.")
            : countedQuantity == current ? (null, "The count matches the record; nothing to adjust.")
            : (countedQuantity, null));

    private async Task<Result> MoveAsync(
        int hospitalId, int fromLocationId, int itemId, int quantity, StockMovementType type,
        int? toLocationId, string userId, string? note)
    {
        await using (var db = await dbFactory.CreateAsync())
        {
            if (!await db.StockLocations.AnyAsync(l => l.Id == fromLocationId && l.HospitalId == hospitalId))
                return Result.Fail("Stock location not found.");
        }

        var result = await ledger.IssueAsync(fromLocationId, itemId, quantity, type, toLocationId, null, userId, note?.Trim());
        if (result.Succeeded) await monitor.TryEvaluateHospitalAsync(hospitalId);
        return result;
    }

    private async Task<Result> ChangeBatchAsync(
        int hospitalId, int batchId, StockMovementType type, string note,
        Func<int, (int? NewQuantity, string? Error)> decide)
    {
        var user = await access.RequireHospitalAsync(hospitalId, Roles.Pharmacist);
        if (string.IsNullOrWhiteSpace(note) || note.Length > 300) return Result.Fail("Give a short reason.");

        int itemId, delta;
        await using (var db = await dbFactory.CreateAsync())
        {
            var batch = await db.StockBatches.Include(b => b.Location)
                .FirstOrDefaultAsync(b => b.Id == batchId && b.Location.HospitalId == hospitalId);
            if (batch is null) return Result.Fail("Batch not found.");
            var (newQuantity, error) = decide(batch.QuantityOnHand);
            if (error is not null) return Result.Fail(error);

            delta = newQuantity!.Value - batch.QuantityOnHand;
            itemId = batch.ItemId;
            batch.QuantityOnHand = newQuantity.Value;
            db.StockMovements.Add(new StockMovement
            {
                HospitalId = hospitalId, Type = type, ItemId = batch.ItemId, BatchId = batch.Id,
                FromLocationId = batch.LocationId,
                Quantity = type == StockMovementType.Wastage ? -delta : delta,
                UserId = user.UserId, AtUtc = clock.GetUtcNow().UtcDateTime, Note = note.Trim(),
            });
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateConcurrencyException) { return Result.Fail("This batch just changed. Refresh and try again."); }
        }

        await audit.RecordAsync($"Stock {type.ToString().ToLowerInvariant()}", nameof(StockBatch), batchId, hospitalId,
            $"{delta:+#;-#;0} units: {note.Trim()}");
        ledger.Publish(hospitalId, itemId);
        await monitor.TryEvaluateHospitalAsync(hospitalId);
        return Result.Ok();
    }
}

/// <summary>Department minimum and par levels, set by the hospital admin.</summary>
public class PolicyService(IAppDbContextFactory dbFactory, AccessGuard access, StockMonitor monitor)
{
    public async Task<List<DepartmentItemPolicy>> ListAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin, Roles.Pharmacist);
        await using var db = await dbFactory.CreateAsync();
        return await db.ItemPolicies.AsNoTracking().Include(p => p.Department).Include(p => p.Item)
            .Where(p => p.Department.HospitalId == hospitalId)
            .OrderBy(p => p.Department.Name).ThenBy(p => p.Item.Name).ToListAsync();
    }

    public async Task<Result> SaveAsync(int hospitalId, PolicyInput input)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        if (new PolicyValidator().ErrorFor(input) is { } error) return Result.Fail(error);

        await using var db = await dbFactory.CreateAsync();
        if (!await db.Departments.AnyAsync(d => d.Id == input.DepartmentId && d.HospitalId == hospitalId))
            return Result.Fail("Choose a department of this hospital.");
        if (await db.ItemPolicies.AnyAsync(p => p.DepartmentId == input.DepartmentId && p.ItemId == input.ItemId && p.Id != input.Id))
            return Result.Fail("This department already has levels for that item.");

        var policy = input.Id == 0
            ? new DepartmentItemPolicy()
            : await db.ItemPolicies.FirstOrDefaultAsync(p => p.Id == input.Id && p.Department.HospitalId == hospitalId);
        if (policy is null) return Result.Fail("Entry not found.");
        policy.DepartmentId = input.DepartmentId;
        policy.ItemId = input.ItemId;
        policy.MinLevel = input.MinLevel;
        policy.ParLevel = input.ParLevel;
        policy.ExpectedUsePerAppointment = input.ExpectedUsePerAppointment;
        policy.LeadTimeDays = input.LeadTimeDays;
        if (input.Id == 0) db.ItemPolicies.Add(policy);
        await db.SaveChangesAsync();

        await monitor.TryEvaluateHospitalAsync(hospitalId);
        return Result.Ok();
    }

    public async Task<Result> DeleteAsync(int hospitalId, int policyId)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        await using var db = await dbFactory.CreateAsync();
        var policy = await db.ItemPolicies.FirstOrDefaultAsync(p => p.Id == policyId && p.Department.HospitalId == hospitalId);
        if (policy is null) return Result.Fail("Entry not found.");
        db.ItemPolicies.Remove(policy);
        await db.SaveChangesAsync();
        return Result.Ok();
    }
}
