using SmartHospital.Application.Ai;
using SmartHospital.Domain.Common;

namespace SmartHospital.AI.Insights;

/// <param name="ForecastNext14">Forecast appointments over the next 14 days.</param>
/// <param name="BookedNext14">Places already taken over the next 14 days.</param>
/// <param name="OfferedNext14">Places the schedules offer over the next 14 days.</param>
public sealed record DepartmentLoad(
    string Department, double ForecastNext14, int BookedNext14, int OfferedNext14,
    double? AvgWaitRecent, double? AvgWaitPrevious, int NoShows, int Closed);

/// <param name="BookedNext7">Places already taken over the next 7 days.</param>
/// <param name="Utilisation30">Share of offered places taken over the last 30 days.</param>
public sealed record DoctorLoad(
    string DoctorName, string Department, int BookedNext7, int OfferedNext7, double Utilisation30, int OfferedLast30);

public sealed record StockRiskSummary(int CriticalAlerts, IReadOnlyList<string> ItemsAtRisk);

/// <summary>
/// Turns the dashboard figures into a short list of named problems with a suggested next step, so a
/// hospital admin sees where scheduling or stock is about to pinch. Plain thresholds, so every finding
/// can be explained; people decide what to do.
/// </summary>
public static class BottleneckDetector
{
    public const double FullShare = 0.9;
    public const double UnderusedShare = 0.3;
    public const double NoShowShare = 0.12;
    public const double WaitRise = 1.25;
    public const double NoticeableWaitMinutes = 10;

    public static IReadOnlyList<Bottleneck> Detect(
        IReadOnlyList<DepartmentLoad> departments, IReadOnlyList<DoctorLoad> doctors, StockRiskSummary stock)
    {
        var found = new List<Bottleneck>();

        foreach (var d in departments)
        {
            var expected = Math.Max(d.ForecastNext14, d.BookedNext14);
            if (d.OfferedNext14 == 0 && expected >= 5)
            {
                found.Add(new Bottleneck(BottleneckKind.DemandOverCapacity, AlertSeverity.Critical, d.Department,
                    $"About {expected:0} visits are expected in {d.Department} over the next 14 days, but no sessions are scheduled.",
                    "Schedule sessions, or point patients to another hospital in the network."));
            }
            else if (d.OfferedNext14 > 0 && expected >= FullShare * d.OfferedNext14)
            {
                var share = expected / d.OfferedNext14;
                found.Add(new Bottleneck(BottleneckKind.DemandOverCapacity,
                    share >= 1 ? AlertSeverity.Critical : AlertSeverity.Warning, d.Department,
                    $"Expected demand in {d.Department} is {Pct(share)} of the {d.OfferedNext14} places offered over the next 14 days.",
                    "Add an extra session or another doctor's clinic, and steer non-urgent bookings to quieter days."));
            }

            if (d.AvgWaitRecent is { } recent && d.AvgWaitPrevious is { } previous
                && recent >= NoticeableWaitMinutes && recent >= previous * WaitRise)
            {
                found.Add(new Bottleneck(BottleneckKind.RisingWaits, AlertSeverity.Warning, d.Department,
                    $"Average wait in {d.Department} rose from {previous:0} to {recent:0} minutes on the previous 30 days.",
                    "Check whether sessions start late or slots are too short; the peak-hours chart shows when it happens."));
            }

            if (d.Closed >= 20 && (double)d.NoShows / d.Closed >= NoShowShare)
            {
                found.Add(new Bottleneck(BottleneckKind.FrequentNoShows, AlertSeverity.Info, d.Department,
                    $"{Pct((double)d.NoShows / d.Closed)} of {d.Department} patients missed their visit in the last 30 days.",
                    "Reminders go out a day ahead; consider a phone call for repeat no-shows. Cancelled places go to the waitlist."));
            }
        }

        foreach (var doctor in doctors)
        {
            if (doctor.OfferedNext7 >= 10 && doctor.BookedNext7 >= FullShare * doctor.OfferedNext7)
            {
                found.Add(new Bottleneck(BottleneckKind.DoctorFullyBooked, AlertSeverity.Warning, doctor.Department,
                    $"{doctor.DoctorName} is {Pct((double)doctor.BookedNext7 / doctor.OfferedNext7)} booked for the next 7 days.",
                    "Open an extra session, or suggest colleagues in the department to new patients.", NamesPerson: true));
            }
            else if (doctor.OfferedLast30 >= 30 && doctor.Utilisation30 < UnderusedShare)
            {
                found.Add(new Bottleneck(BottleneckKind.UnderusedSessions, AlertSeverity.Info, doctor.Department,
                    $"Only {Pct(doctor.Utilisation30)} of {doctor.DoctorName}'s places were taken in the last 30 days.",
                    "Consider fewer or shorter sessions, or moving them to busier times.", NamesPerson: true));
            }
        }

        if (stock.ItemsAtRisk.Count > 0)
        {
            found.Add(new Bottleneck(BottleneckKind.StockRisk,
                stock.CriticalAlerts > 0 ? AlertSeverity.Critical : AlertSeverity.Warning, "Pharmacy",
                $"{stock.ItemsAtRisk.Count} item(s) may run short before resupply: {string.Join(", ", stock.ItemsAtRisk.Take(4))}{(stock.ItemsAtRisk.Count > 4 ? "…" : "")}.",
                "Review the drafted allocation requests and the rebalancing suggestions on the pharmacy pages."));
        }

        return found.OrderByDescending(b => b.Severity).ThenBy(b => b.Kind).ThenBy(b => b.Area).ToList();
    }

    private static string Pct(double share) => $"{share * 100:0}%";
}
