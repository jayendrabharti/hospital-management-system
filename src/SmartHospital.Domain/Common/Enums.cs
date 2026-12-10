namespace SmartHospital.Domain.Common;

public enum HospitalStatus { Pending, Approved, Suspended }

public enum TimeOfDayPreference { Any, Morning, Afternoon, Evening }

public enum ScheduleExceptionType { Leave, ExtraSession }

public enum AppointmentStatus { Confirmed, CheckedIn, InProgress, Completed, Cancelled, NoShow, Rescheduled }

public enum AppointmentSource { Patient, Reception }

public enum WaitlistStatus { Waiting, Booked, Cancelled, Expired }

public enum ItemCategory { Ointment, Tablet, Injection, Syrup, Consumable, Other }

public enum StockLocationType { CentralPharmacy, Department }

public enum StockMovementType { Receipt, Transfer, Consumption, Wastage, Adjustment, Return }

public enum AllocationStatus { Suggested, Pending, Fulfilled, PartiallyApproved, Rejected }

public enum AllocationSource { Manual, System }

public enum AlertType { LowStock, ProjectedStockout, ExpiryRisk, UnusualConsumption }

public enum AlertSeverity { Info, Warning, Critical }

public enum AlertStatus { Open, Acknowledged, Resolved }

public enum ForecastMethod { Ssa, SeasonalNaive }

public enum NotificationType { Appointment, Schedule, Inventory, System }
