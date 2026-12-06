using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Common;
using SmartHospital.Application.Notifications;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;
using SmartHospital.Domain.Operations;

namespace SmartHospital.Application.Inventory;

public class AllocationService(
    IAppDbContextFactory dbFactory,
    AccessGuard access,
    StockLedger ledger,
    StockMonitor monitor,
    Notifier notifier,
    AuditService audit,
    IRealtimeBus bus,
    TimeProvider clock)
{
    private static readonly string[] Requesters = [Roles.Pharmacist, Roles.HospitalAdmin];

    public async Task<List<AllocationRequest>> ListAsync(int hospitalId, bool includeClosed = false)
    {
        await access.RequireHospitalAsync(hospitalId, Requesters);
        await using var db = await dbFactory.CreateAsync();
        return await db.AllocationRequests.AsNoTracking().Include(r => r.Department).Include(r => r.Item)
            .Where(r => r.HospitalId == hospitalId
                        && (includeClosed || r.Status == AllocationStatus.Suggested || r.Status == AllocationStatus.Pending))
            .OrderByDescending(r => r.CreatedAtUtc).Take(200).ToListAsync();
    }

    public async Task<Result> CreateAsync(int hospitalId, int departmentId, int itemId, int quantity, string? reason)
    {
        var user = await access.RequireHospitalAsync(hospitalId, Requesters);
        if (quantity is < 1 or > 1_000_000) return Result.Fail("Enter a quantity of at least 1.");
        if (reason is { Length: > 300 }) return Result.Fail("Keep the reason under 300 characters.");

        await using var db = await dbFactory.CreateAsync();
        if (!await db.Departments.AnyAsync(d => d.Id == departmentId && d.HospitalId == hospitalId))
            return Result.Fail("Choose a department of this hospital.");
        if (!await db.InventoryItems.AnyAsync(i => i.Id == itemId && i.IsActive)) return Result.Fail("Choose an item.");

        db.AllocationRequests.Add(new AllocationRequest
        {
            HospitalId = hospitalId, DepartmentId = departmentId, ItemId = itemId, RequestedQty = quantity,
            Reason = reason?.Trim(), RequestedByUserId = user.UserId, CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync();
        Publish(hospitalId);
        await notifier.SendToHospitalRoleAsync(hospitalId, Roles.Pharmacist, new Notice(NotificationType.Inventory,
            "New allocation request", "A department needs stock.", "/pharmacy/requests"));
        return Result.Ok();
    }

    /// <summary>Approves a quantity and moves it from the central pharmacy to the department in one step.</summary>
    public async Task<Result> ApproveAsync(int hospitalId, int requestId, int quantity, string? note)
    {
        var user = await access.RequireHospitalAsync(hospitalId, Roles.Pharmacist);
        if (quantity < 1) return Result.Fail("Approve at least 1 unit, or reject the request.");
        if (note is { Length: > 300 }) return Result.Fail("Keep the note under 300 characters.");

        AllocationRequest? request;
        int centralId, departmentLocationId;
        await using (var db = await dbFactory.CreateAsync())
        {
            request = await db.AllocationRequests.AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == requestId && r.HospitalId == hospitalId);
            if (request is not { IsOpen: true }) return Result.Fail("This request has already been handled.");
            centralId = await db.StockLocations
                .Where(l => l.HospitalId == hospitalId && l.Type == StockLocationType.CentralPharmacy)
                .Select(l => l.Id).FirstAsync();
            departmentLocationId = await db.StockLocations.Where(l => l.DepartmentId == request.DepartmentId)
                .Select(l => l.Id).FirstAsync();
        }

        var moved = await ledger.IssueAsync(centralId, request.ItemId, quantity, StockMovementType.Transfer,
            departmentLocationId, null, user.UserId, $"Allocation request #{requestId}",
            async db =>
            {
                var tracked = await db.AllocationRequests.SingleAsync(r => r.Id == requestId);
                if (!tracked.IsOpen) return "This request has already been handled.";
                tracked.ApprovedQty = quantity;
                tracked.Status = quantity < tracked.RequestedQty ? AllocationStatus.PartiallyApproved : AllocationStatus.Fulfilled;
                tracked.ReviewedByUserId = user.UserId;
                tracked.ReviewedAtUtc = clock.GetUtcNow().UtcDateTime;
                tracked.ReviewNote = note?.Trim();
                return null;
            });
        if (!moved.Succeeded) return moved;

        if (request.SuggestedQty is { } suggested)
        {
            await audit.RecordAsync(suggested == quantity ? "AI suggestion accepted" : "AI suggestion overridden",
                nameof(AllocationRequest), requestId, hospitalId, $"Suggested {suggested}, approved {quantity}");
        }
        else
        {
            await audit.RecordAsync("Allocation approved", nameof(AllocationRequest), requestId, hospitalId,
                $"Requested {request.RequestedQty}, approved {quantity}");
        }

        Publish(hospitalId);
        await notifier.SendAsync([request.RequestedByUserId], new Notice(NotificationType.Inventory,
            "Allocation approved", $"{quantity} units were transferred."));
        await monitor.TryEvaluateHospitalAsync(hospitalId);
        return Result.Ok();
    }

    public async Task<Result> RejectAsync(int hospitalId, int requestId, string note)
    {
        var user = await access.RequireHospitalAsync(hospitalId, Roles.Pharmacist);
        if (string.IsNullOrWhiteSpace(note) || note.Length > 300) return Result.Fail("Give a short reason for rejecting.");

        await using var db = await dbFactory.CreateAsync();
        var request = await db.AllocationRequests.FirstOrDefaultAsync(r => r.Id == requestId && r.HospitalId == hospitalId);
        if (request is not { IsOpen: true }) return Result.Fail("This request has already been handled.");
        request.Status = AllocationStatus.Rejected;
        request.ReviewedByUserId = user.UserId;
        request.ReviewedAtUtc = clock.GetUtcNow().UtcDateTime;
        request.ReviewNote = note.Trim();
        await db.SaveChangesAsync();

        await audit.RecordAsync(request.SuggestedQty is null ? "Allocation rejected" : "AI suggestion rejected",
            nameof(AllocationRequest), requestId, hospitalId, note.Trim());
        Publish(hospitalId);
        await notifier.SendAsync([request.RequestedByUserId], new Notice(NotificationType.Inventory,
            "Allocation rejected", note.Trim()));
        return Result.Ok();
    }

    private void Publish(int hospitalId) =>
        bus.Publish(Topics.Hospital(hospitalId), new RealtimeEvent(RealtimeEventType.AllocationRequestChanged));
}

public class AlertService(
    IAppDbContextFactory dbFactory,
    AccessGuard access,
    StockMonitor monitor,
    AuditService audit,
    IRealtimeBus bus,
    TimeProvider clock)
{
    private static readonly string[] Viewers = [Roles.Pharmacist, Roles.HospitalAdmin];

    public async Task<List<InventoryAlert>> ListAsync(int hospitalId, bool includeResolved = false)
    {
        await access.RequireHospitalAsync(hospitalId, Viewers);
        await using var db = await dbFactory.CreateAsync();
        return await db.InventoryAlerts.AsNoTracking().Include(a => a.Item).Include(a => a.Location)
            .Where(a => a.HospitalId == hospitalId && (includeResolved || a.Status != AlertStatus.Resolved))
            .OrderBy(a => a.Status).ThenByDescending(a => a.Severity).ThenByDescending(a => a.CreatedAtUtc)
            .Take(200).ToListAsync();
    }

    public async Task RefreshAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Viewers);
        await monitor.EvaluateAsync(hospitalId, null);
    }

    public Task<Result> AcknowledgeAsync(int hospitalId, int alertId) =>
        SetStatusAsync(hospitalId, alertId, AlertStatus.Acknowledged);

    public Task<Result> ResolveAsync(int hospitalId, int alertId) =>
        SetStatusAsync(hospitalId, alertId, AlertStatus.Resolved);

    private async Task<Result> SetStatusAsync(int hospitalId, int alertId, AlertStatus status)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.Pharmacist);
        await using var db = await dbFactory.CreateAsync();
        var alert = await db.InventoryAlerts.FirstOrDefaultAsync(a => a.Id == alertId && a.HospitalId == hospitalId);
        if (alert is null || alert.Status == AlertStatus.Resolved) return Result.Fail("This alert is already closed.");
        alert.Status = status;
        alert.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
        if (status == AlertStatus.Resolved) alert.ResolvedAtUtc = alert.UpdatedAtUtc;
        await db.SaveChangesAsync();

        await audit.RecordAsync($"Alert {status.ToString().ToLowerInvariant()}", nameof(InventoryAlert), alertId,
            hospitalId, alert.Message);
        bus.Publish(Topics.Hospital(hospitalId), new RealtimeEvent(RealtimeEventType.AlertRaised, alertId));
        return Result.Ok();
    }
}
