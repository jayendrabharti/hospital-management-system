using SmartHospital.Domain.Common;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Ai;

// ---- Forecasting and anomaly detection ----

public sealed record DailyPoint(DateOnly Date, double Value);

public sealed record ForecastPoint(DateOnly Date, double Value, double Lower, double Upper);

/// <param name="BacktestMape">Mean absolute percentage error on held-out days, 0.2 meaning 20%.</param>
public sealed record SeriesForecast(ForecastMethod Method, IReadOnlyList<ForecastPoint> Points, double? BacktestMape);

public interface IForecaster
{
    /// <param name="history">Consecutive days, oldest first, with zeros for days without activity.</param>
    SeriesForecast Forecast(IReadOnlyList<DailyPoint> history, int horizonDays);
}

public sealed record Spike(DateOnly Date, double Value, double Baseline);

public interface IAnomalyDetector
{
    IReadOnlyList<Spike> DetectSpikes(IReadOnlyList<DailyPoint> history);
}

// ---- Slot recommendation ----

/// <param name="PredictedLoad">Expected share of capacity used that day, 0..1.</param>
/// <param name="AverageDelayMinutes">How late this session has typically started; null without history.</param>
public sealed record SlotCandidate(
    AvailableSlot Slot,
    string TimeZoneId,
    int DoctorId, string DoctorName,
    int HospitalId, string HospitalName,
    double DoctorRating, int DoctorRatingCount,
    double HospitalRating, int HospitalRatingCount,
    decimal Fee,
    double PredictedLoad,
    double? AverageDelayMinutes)
{
    public DateTime LocalStart => HospitalTime.ToLocal(Slot.StartUtc, TimeZoneId);
}

public sealed record SlotRecommendation(SlotCandidate Candidate, double Score, IReadOnlyList<string> Reasons);

public interface ISlotRecommender
{
    IReadOnlyList<SlotRecommendation> Rank(
        IReadOnlyList<SlotCandidate> candidates, TimeOfDayPreference preference, DateTime nowUtc, int top);
}

// ---- Operational insights ----

public sealed record HeatCell(DayOfWeek Day, int Hour, int Appointments);

public sealed record WeeklyPoint(DateOnly WeekStart, double? AvgWaitMinutes, int Appointments, int NoShows, int Cancellations);

public sealed record DoctorUtilisation(string DoctorName, string Department, int BookedSlots, int OfferedSlots)
{
    public double Rate => OfferedSlots == 0 ? 0 : (double)BookedSlots / OfferedSlots;
}

public sealed record DepartmentDemand(string Department, int Last30Days, double Next14DaysForecast, double? AvgWaitMinutes);

public sealed record ItemUsage(
    string Item, string Category, int ConsumedLast30Days, int ConsumedPrevious30Days, int WastedLast90Days, int OnHand)
{
    /// <summary>Monthly consumption relative to current stock; higher means faster moving.</summary>
    public double? Turnover => OnHand == 0 ? null : (double)ConsumedLast30Days / OnHand;
}

public enum BottleneckKind { DemandOverCapacity, DoctorFullyBooked, RisingWaits, FrequentNoShows, UnderusedSessions, StockRisk }

/// <param name="Area">The department, or "Pharmacy"; never a person.</param>
/// <param name="NamesPerson">True when <paramref name="Finding"/> names a doctor, so it stays on this server.</param>
public sealed record Bottleneck(
    BottleneckKind Kind, AlertSeverity Severity, string Area, string Finding, string Suggestion, bool NamesPerson = false);

public sealed record HospitalInsights(
    string HospitalName,
    int AppointmentsLast30Days,
    double? AvgWaitMinutes,
    double? PreviousAvgWaitMinutes,
    double NoShowRate,
    double CancellationRate,
    double Utilisation,
    int OpenAlerts,
    IReadOnlyList<HeatCell> PeakHours,
    IReadOnlyList<WeeklyPoint> Weekly,
    IReadOnlyList<DoctorUtilisation> Doctors,
    IReadOnlyList<DepartmentDemand> Departments,
    IReadOnlyList<ItemUsage> Items,
    IReadOnlyList<Bottleneck> Bottlenecks);

public interface IInsightsAggregator
{
    Task<HospitalInsights> BuildAsync(int hospitalId, CancellationToken cancellationToken = default);
}

// ---- Optional language-model digest ----

public sealed record NarrationResult(string? Markdown, string? Model, string? Error);

public interface IInsightNarrator
{
    bool IsAvailable { get; }

    /// <param name="statisticsJson">Aggregated figures only: no patient or staff identities.</param>
    Task<NarrationResult> SummariseAsync(string statisticsJson, CancellationToken cancellationToken = default);
}
