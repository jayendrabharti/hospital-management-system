using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartHospital.Application.Common;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Operations;

namespace SmartHospital.Application.Ai;

public class InsightsService(
    IAppDbContextFactory dbFactory,
    AccessGuard access,
    IInsightsAggregator aggregator,
    IInsightNarrator narrator,
    AuditService audit,
    TimeProvider clock)
{
    public bool DigestAvailable => narrator.IsAvailable;

    public async Task<HospitalInsights> GetAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        return await aggregator.BuildAsync(hospitalId);
    }

    public async Task<InsightDigest?> GetLatestDigestAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        await using var db = await dbFactory.CreateAsync();
        return await db.InsightDigests.AsNoTracking().Where(d => d.HospitalId == hospitalId)
            .OrderByDescending(d => d.GeneratedAtUtc).FirstOrDefaultAsync();
    }

    public async Task<Result> GenerateDigestAsync(int hospitalId)
    {
        await access.RequireHospitalAsync(hospitalId, Roles.HospitalAdmin);
        if (!narrator.IsAvailable) return Result.Fail("The AI digest is not configured on this server.");

        var narration = await narrator.SummariseAsync(Anonymise(await aggregator.BuildAsync(hospitalId)));
        if (narration.Markdown is null) return Result.Fail(narration.Error ?? "The digest could not be generated.");

        var now = clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        await using var db = await dbFactory.CreateAsync();
        db.InsightDigests.Add(new InsightDigest
        {
            HospitalId = hospitalId, WeekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)),
            Markdown = narration.Markdown, Model = narration.Model ?? "unknown", GeneratedAtUtc = now,
        });
        await db.SaveChangesAsync();
        await audit.RecordAsync("AI digest generated", nameof(InsightDigest), null, hospitalId, narration.Model);
        return Result.Ok();
    }

    /// <summary>
    /// What leaves the server: aggregated figures only. The hospital's name is dropped and
    /// doctors are replaced by letters.
    /// </summary>
    public static string Anonymise(HospitalInsights insights) => JsonSerializer.Serialize(new
    {
        periodNote = "Last 30 days unless a field says otherwise.",
        insights.AppointmentsLast30Days,
        averageWaitMinutes = Round(insights.AvgWaitMinutes),
        previousAverageWaitMinutes = Round(insights.PreviousAvgWaitMinutes),
        noShowRate = Math.Round(insights.NoShowRate, 3),
        cancellationRate = Math.Round(insights.CancellationRate, 3),
        slotUtilisation = Math.Round(insights.Utilisation, 3),
        openInventoryAlerts = insights.OpenAlerts,
        busiestHours = insights.PeakHours.OrderByDescending(c => c.Appointments).Take(6)
            .Select(c => new { day = c.Day.ToString(), hour = c.Hour, appointmentsLast90Days = c.Appointments }),
        weekly = insights.Weekly.Select(w => new
        {
            weekStart = w.WeekStart.ToString("yyyy-MM-dd"), averageWaitMinutes = Round(w.AvgWaitMinutes),
            w.Appointments, w.NoShows, w.Cancellations,
        }),
        departments = insights.Departments.Select(d => new
        {
            d.Department, appointmentsLast30Days = d.Last30Days,
            forecastNext14Days = Math.Round(d.Next14DaysForecast), averageWaitMinutes = Round(d.AvgWaitMinutes),
        }),
        doctors = insights.Doctors.Select((d, i) => new
        {
            doctor = $"Doctor {i + 1}", d.Department, utilisation = Math.Round(d.Rate, 3),
        }),
        stock = insights.Items.Select(i => new
        {
            i.Item, i.Category, i.ConsumedLast30Days, i.ConsumedPrevious30Days, i.WastedLast90Days, i.OnHand,
        }),
        // Findings that name a doctor stay here; only their kind and department go out.
        bottlenecks = insights.Bottlenecks.Select(b => new
        {
            kind = b.Kind.ToString(), severity = b.Severity.ToString(), area = b.Area,
            finding = b.NamesPerson ? null : b.Finding,
        }),
    });

    private static double? Round(double? value) => value is { } v ? Math.Round(v, 1) : null;
}
