using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;

namespace SmartHospital.Domain.Operations;

public class ForecastResult : Entity
{
    public int HospitalId { get; set; }
    public int DepartmentId { get; set; }
    /// <summary>Null for appointment-demand series; set for item-consumption series.</summary>
    public int? ItemId { get; set; }
    public string SeriesKey { get; set; } = "";
    public DateOnly Date { get; set; }
    public double Value { get; set; }
    public double Lower { get; set; }
    public double Upper { get; set; }
    public ForecastMethod Method { get; set; }
    public double? BacktestMape { get; set; }
    public DateTime GeneratedAtUtc { get; set; }
}

public static class SeriesKeys
{
    public static string Appointments(int departmentId) => $"appt:dept:{departmentId}";
    public static string Consumption(int departmentId, int itemId) => $"use:dept:{departmentId}:item:{itemId}";
}

public class InventoryAlert : Entity
{
    public int HospitalId { get; set; }
    public AlertType Type { get; set; }
    public AlertSeverity Severity { get; set; }
    public int ItemId { get; set; }
    public InventoryItem Item { get; set; } = null!;
    public int LocationId { get; set; }
    public StockLocation Location { get; set; } = null!;
    public int? BatchId { get; set; }
    public string Message { get; set; } = "";
    public int? SuggestedQty { get; set; }
    public AlertStatus Status { get; set; } = AlertStatus.Open;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
}

public class InsightDigest : Entity
{
    public int HospitalId { get; set; }
    public DateOnly WeekStart { get; set; }
    public string Markdown { get; set; } = "";
    public string Model { get; set; } = "";
    public DateTime GeneratedAtUtc { get; set; }
}

public class Notification : Entity
{
    public string UserId { get; set; } = "";
    public NotificationType Type { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string? Link { get; set; }
    public bool IsRead { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public class AuditLog : Entity
{
    public string UserId { get; set; } = "";
    public string UserName { get; set; } = "";
    public int? HospitalId { get; set; }
    public string Action { get; set; } = "";
    public string EntityType { get; set; } = "";
    public int? EntityId { get; set; }
    public string? Details { get; set; }
    public DateTime AtUtc { get; set; }
}
