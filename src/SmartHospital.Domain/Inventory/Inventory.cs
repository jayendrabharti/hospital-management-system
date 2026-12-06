using SmartHospital.Domain.Common;
using SmartHospital.Domain.Network;

namespace SmartHospital.Domain.Inventory;

/// <summary>Network-wide catalogue entry.</summary>
public class InventoryItem : Entity
{
    public string Name { get; set; } = "";
    public string? GenericName { get; set; }
    public ItemCategory Category { get; set; }
    public string Unit { get; set; } = "";
    public string? Strength { get; set; }
    public bool IsActive { get; set; } = true;
}

public class StockLocation : Entity
{
    public int HospitalId { get; set; }
    public Hospital Hospital { get; set; } = null!;
    public StockLocationType Type { get; set; }
    public int? DepartmentId { get; set; }
    public Department? Department { get; set; }
    public string Name { get; set; } = "";
}

public class StockBatch : Entity
{
    public int LocationId { get; set; }
    public StockLocation Location { get; set; } = null!;
    public int ItemId { get; set; }
    public InventoryItem Item { get; set; } = null!;
    public string BatchNo { get; set; } = "";
    public DateOnly ExpiryDate { get; set; }
    public int QuantityOnHand { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
    /// <summary>Optimistic concurrency token so two issues cannot spend the same units.</summary>
    public byte[] RowVersion { get; set; } = [];

    public bool IsExpired(DateOnly today) => ExpiryDate < today;
}

/// <summary>Immutable ledger line. Quantity is positive except for downward adjustments.</summary>
public class StockMovement : Entity
{
    public int HospitalId { get; set; }
    public StockMovementType Type { get; set; }
    public int ItemId { get; set; }
    public InventoryItem Item { get; set; } = null!;
    public int? BatchId { get; set; }
    public int? FromLocationId { get; set; }
    public StockLocation? FromLocation { get; set; }
    public int? ToLocationId { get; set; }
    public StockLocation? ToLocation { get; set; }
    public int Quantity { get; set; }
    public int? AppointmentId { get; set; }
    public string UserId { get; set; } = "";
    public DateTime AtUtc { get; set; }
    public string? Note { get; set; }
}

/// <summary>What a department should hold of an item, and how much a typical visit uses.</summary>
public class DepartmentItemPolicy : Entity
{
    public int DepartmentId { get; set; }
    public Department Department { get; set; } = null!;
    public int ItemId { get; set; }
    public InventoryItem Item { get; set; } = null!;
    public int MinLevel { get; set; }
    public int ParLevel { get; set; }
    public double ExpectedUsePerAppointment { get; set; }
    public int LeadTimeDays { get; set; } = 3;
}

public class AllocationRequest : Entity
{
    public int HospitalId { get; set; }
    public int DepartmentId { get; set; }
    public Department Department { get; set; } = null!;
    public int ItemId { get; set; }
    public InventoryItem Item { get; set; } = null!;
    public int RequestedQty { get; set; }
    /// <summary>The system's proposal, kept so overrides can be audited.</summary>
    public int? SuggestedQty { get; set; }
    public int? ApprovedQty { get; set; }
    public AllocationStatus Status { get; set; } = AllocationStatus.Pending;
    public AllocationSource Source { get; set; } = AllocationSource.Manual;
    public string? Reason { get; set; }
    public string? ReviewNote { get; set; }
    public string? RequestedByUserId { get; set; }
    public string? ReviewedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ReviewedAtUtc { get; set; }

    public bool IsOpen => Status is AllocationStatus.Suggested or AllocationStatus.Pending;
}
