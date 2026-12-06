using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SmartHospital.Application.Common;
using SmartHospital.Application.Inventory;
using SmartHospital.Application.Notifications;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Inventory;
using SmartHospital.Domain.Operations;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.Application.Ai;

public sealed record SeriesOption(int DepartmentId, string DepartmentName, int? ItemId, string? ItemName)
{
    public string Label => ItemId is null ? $"{DepartmentName} · appointments" : $"{DepartmentName} · {ItemName}";
}

/// <param name="Backtest">What the model predicts for the last two weeks when it is not shown them.</param>
public sealed record ForecastView(
    IReadOnlyList<DailyPoint> History, IReadOnlyList<ForecastResult> Forecast, IReadOnlyList<ForecastPoint> Backtest)
{
    public ForecastResult? Summary => Forecast.Count > 0 ? Forecast[0] : null;
}

/// <summary>Builds daily series, stores forecasts and raises unusual-consumption alerts.</summary>
public class ForecastService(
    IAppDbContextFactory dbFactory,
    AccessGuard access,
    IForecaster forecaster,
    IAnomalyDetector anomalies,
    StockMonitor monitor,
    Notifier notifier,
    IRealtimeBus bus,
    TimeProvider clock,
    ILogger<ForecastService> logger)
{
    public const int HistoryDays = 180;
    public const int HorizonDays = 14;
    private const int BacktestDays = 14;
    private const int RecentSpikeDays = 7;
    private static readonly string[] Viewers = [Roles.Pharmacist, Roles.HospitalAdmin];

    public async Task RecomputeAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Viewers);
        await RunHospitalAsync(hospitalId);
    }

    /// <summary>System entry point for the scheduled job and the seeder; no user is involved.</summary>
    public async Task RunAllAsync(CancellationToken cancellationToken = default)
    {
        List<int> ids;
        await using (var db = await dbFactory.CreateAsync(cancellationToken))
        {
            ids = await db.Hospitals.Where(h => h.Status == HospitalStatus.Approved)
                .Select(h => h.Id).ToListAsync(cancellationToken);
        }

        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { await RunHospitalAsync(id); }
            catch (Exception ex) { logger.LogError(ex, "Forecasting failed for hospital {HospitalId}", id); }
        }
    }

    public async Task<List<SeriesOption>> ListSeriesAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Viewers);
        await using var db = await dbFactory.CreateAsync();
        var departments = await db.Departments.AsNoTracking().Where(d => d.HospitalId == hospitalId)
            .OrderBy(d => d.Name).ToListAsync();
        var policies = await db.ItemPolicies.AsNoTracking().Include(p => p.Item)
            .Where(p => p.Department.HospitalId == hospitalId).ToListAsync();

        return departments.SelectMany(d => new[] { new SeriesOption(d.Id, d.Name, null, null) }
            .Concat(policies.Where(p => p.DepartmentId == d.Id).OrderBy(p => p.Item.Name)
                .Select(p => new SeriesOption(d.Id, d.Name, p.ItemId, p.Item.Name)))).ToList();
    }

    public async Task<ForecastView> GetViewAsync(int hospitalId, int departmentId, int? itemId, int historyDays = 60)
    {
        await access.RequireHospitalAsync(hospitalId, Viewers);
        await using var db = await dbFactory.CreateAsync();
        if (!await db.Departments.AnyAsync(d => d.Id == departmentId && d.HospitalId == hospitalId))
            throw new ForbiddenException();

        var (zone, today) = await LocalTodayAsync(db, hospitalId);
        var from = today.AddDays(-HistoryDays);
        var history = itemId is { } item
            ? (await ConsumptionAsync(db, hospitalId, zone, from, today)).GetValueOrDefault((departmentId, item))
            : (await DemandAsync(db, hospitalId, zone, from, today)).GetValueOrDefault(departmentId);

        var forecast = await db.Forecasts.AsNoTracking()
            .Where(f => f.HospitalId == hospitalId && f.DepartmentId == departmentId && f.ItemId == itemId && f.Date >= today)
            .OrderBy(f => f.Date).ToListAsync();

        var series = Series(history ?? [], from, today);
        IReadOnlyList<ForecastPoint> backtest = series.Count >= BacktestDays * 3
            ? forecaster.Forecast(series.SkipLast(BacktestDays).ToList(), BacktestDays).Points
            : [];
        return new ForecastView(series.TakeLast(historyDays).ToList(), forecast, backtest);
    }

    private async Task RunHospitalAsync(int hospitalId)
    {
        var raised = new List<string>();
        await using (var db = await dbFactory.CreateAsync())
        {
            var (zone, today) = await LocalTodayAsync(db, hospitalId);
            var from = today.AddDays(-HistoryDays);
            var demand = await DemandAsync(db, hospitalId, zone, from, today);
            var consumption = await ConsumptionAsync(db, hospitalId, zone, from, today);
            var now = clock.GetUtcNow().UtcDateTime;

            var results = new List<ForecastResult>();
            foreach (var (departmentId, counts) in demand)
                results.AddRange(Forecast(hospitalId, departmentId, null, Series(counts, from, today), now));

            var locations = await db.StockLocations.AsNoTracking()
                .Where(l => l.HospitalId == hospitalId && l.DepartmentId != null)
                .ToDictionaryAsync(l => l.DepartmentId!.Value);
            var items = await db.InventoryItems.AsNoTracking().ToDictionaryAsync(i => i.Id, i => i.Name);
            var openSpikes = await db.InventoryAlerts
                .Where(a => a.HospitalId == hospitalId && a.Type == AlertType.UnusualConsumption && a.Status != AlertStatus.Resolved)
                .ToListAsync();

            foreach (var ((departmentId, itemId), counts) in consumption)
            {
                var series = Series(counts, from, today);
                results.AddRange(Forecast(hospitalId, departmentId, itemId, series, now));
                if (!locations.TryGetValue(departmentId, out var location)) continue;

                var spike = anomalies.DetectSpikes(series)
                    .Where(s => s.Date >= today.AddDays(-RecentSpikeDays))
                    .OrderByDescending(s => s.Value).FirstOrDefault();
                var open = openSpikes.FirstOrDefault(a => a.LocationId == location.Id && a.ItemId == itemId);
                if (spike is null)
                {
                    if (open is not null)
                    {
                        open.Status = AlertStatus.Resolved;
                        open.ResolvedAtUtc = now;
                    }

                    continue;
                }

                var message =
                    $"{items[itemId]} at {location.Name}: {spike.Value:0} units used on {spike.Date:d MMM}, against a typical {spike.Baseline:0.#} a day.";
                if (open is null)
                {
                    db.InventoryAlerts.Add(new InventoryAlert
                    {
                        HospitalId = hospitalId, Type = AlertType.UnusualConsumption, Severity = AlertSeverity.Warning,
                        ItemId = itemId, LocationId = location.Id, Message = message, CreatedAtUtc = now, UpdatedAtUtc = now,
                    });
                    raised.Add(message);
                }
                else if (open.Message != message)
                {
                    open.Message = message;
                    open.UpdatedAtUtc = now;
                }
            }

            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Forecasts.Where(f => f.HospitalId == hospitalId).ExecuteDeleteAsync();
            db.Forecasts.AddRange(results);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        bus.Publish(Topics.Hospital(hospitalId), new RealtimeEvent(RealtimeEventType.AlertRaised));
        if (raised.Count > 0)
        {
            await notifier.SendToHospitalRoleAsync(hospitalId, Roles.Pharmacist, new Notice(NotificationType.Inventory,
                "Unusual consumption detected", string.Join(" ", raised.Take(3)), "/pharmacy/alerts"));
        }

        await monitor.TryEvaluateHospitalAsync(hospitalId);
    }

    private IEnumerable<ForecastResult> Forecast(
        int hospitalId, int departmentId, int? itemId, IReadOnlyList<DailyPoint> series, DateTime now)
    {
        if (series.Count == 0) return [];
        var forecast = forecaster.Forecast(series, HorizonDays);
        var key = itemId is { } item ? SeriesKeys.Consumption(departmentId, item) : SeriesKeys.Appointments(departmentId);
        return forecast.Points.Select(p => new ForecastResult
        {
            HospitalId = hospitalId, DepartmentId = departmentId, ItemId = itemId, SeriesKey = key,
            Date = p.Date, Value = p.Value, Lower = p.Lower, Upper = p.Upper,
            Method = forecast.Method, BacktestMape = forecast.BacktestMape, GeneratedAtUtc = now,
        }).ToList();
    }

    /// <summary>One point per day up to yesterday, starting at the first day with any activity.</summary>
    public static List<DailyPoint> Series(IReadOnlyDictionary<DateOnly, double> counts, DateOnly from, DateOnly today)
    {
        var series = new List<DailyPoint>();
        for (var date = from; date < today; date = date.AddDays(1))
        {
            var value = counts.GetValueOrDefault(date);
            if (series.Count == 0 && value == 0) continue;
            series.Add(new DailyPoint(date, value));
        }

        return series;
    }

    private async Task<(TimeZoneInfo Zone, DateOnly Today)> LocalTodayAsync(IAppDbContext db, int hospitalId)
    {
        var id = await db.Hospitals.Where(h => h.Id == hospitalId).Select(h => h.TimeZoneId).SingleAsync();
        var zone = HospitalTime.Zone(id);
        return (zone, HospitalTime.LocalDate(clock.GetUtcNow().UtcDateTime, zone));
    }

    private static async Task<Dictionary<int, Dictionary<DateOnly, double>>> DemandAsync(
        IAppDbContext db, int hospitalId, TimeZoneInfo zone, DateOnly from, DateOnly today)
    {
        var (start, end) = HospitalTime.UtcRange(from, today.AddDays(-1), zone);
        var rows = await db.Appointments.AsNoTracking()
            .Where(a => a.Affiliation.HospitalId == hospitalId && a.StartUtc >= start && a.StartUtc < end
                        && a.Status != AppointmentStatus.Cancelled && a.Status != AppointmentStatus.Rescheduled)
            .Select(a => new { a.Affiliation.DepartmentId, a.StartUtc }).ToListAsync();

        return rows.GroupBy(r => r.DepartmentId).ToDictionary(
            g => g.Key,
            g => g.GroupBy(r => HospitalTime.LocalDate(r.StartUtc, zone))
                .ToDictionary(d => d.Key, d => (double)d.Count()));
    }

    private static async Task<Dictionary<(int, int), Dictionary<DateOnly, double>>> ConsumptionAsync(
        IAppDbContext db, int hospitalId, TimeZoneInfo zone, DateOnly from, DateOnly today)
    {
        var (start, end) = HospitalTime.UtcRange(from, today.AddDays(-1), zone);
        var rows = await db.StockMovements.AsNoTracking()
            .Where(m => m.HospitalId == hospitalId && m.Type == StockMovementType.Consumption
                        && m.AtUtc >= start && m.AtUtc < end && m.FromLocation!.DepartmentId != null)
            .Select(m => new { DepartmentId = m.FromLocation!.DepartmentId!.Value, m.ItemId, m.AtUtc, m.Quantity })
            .ToListAsync();

        return rows.GroupBy(r => (r.DepartmentId, r.ItemId)).ToDictionary(
            g => g.Key,
            g => g.GroupBy(r => HospitalTime.LocalDate(r.AtUtc, zone))
                .ToDictionary(d => d.Key, d => (double)d.Sum(r => r.Quantity)));
    }
}
