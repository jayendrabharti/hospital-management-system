using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartHospital.AI.Forecasting;
using SmartHospital.AI.Recommendation;
using SmartHospital.Application.Ai;
using SmartHospital.Domain.Common;
using SmartHospital.Domain.Scheduling;

namespace SmartHospital.UnitTests;

public class ForecasterTests
{
    private readonly DemandForecaster _forecaster = new(NullLogger<DemandForecaster>.Instance);

    /// <summary>Busy Mondays, closed Sundays, ordinary other days.</summary>
    private static List<DailyPoint> Weekly(int days)
    {
        var start = new DateOnly(2026, 1, 5); // a Monday
        return Enumerable.Range(0, days).Select(i =>
        {
            var date = start.AddDays(i);
            double value = date.DayOfWeek switch { DayOfWeek.Monday => 20, DayOfWeek.Sunday => 0, _ => 10 };
            return new DailyPoint(date, value);
        }).ToList();
    }

    [Fact]
    public void A_short_history_uses_the_seasonal_average()
    {
        var forecast = _forecaster.Forecast(Weekly(21), 7);

        Assert.Equal(ForecastMethod.SeasonalNaive, forecast.Method);
        Assert.Equal(20, forecast.Points.Single(p => p.Date.DayOfWeek == DayOfWeek.Monday).Value, 3);
        Assert.Equal(0, forecast.Points.Single(p => p.Date.DayOfWeek == DayOfWeek.Sunday).Value, 3);
    }

    [Fact]
    public void A_long_history_follows_the_weekly_shape()
    {
        var history = Weekly(120);

        var forecast = _forecaster.Forecast(history, 14);

        Assert.Equal(14, forecast.Points.Count);
        Assert.Equal(history[^1].Date.AddDays(1), forecast.Points[0].Date);
        var monday = forecast.Points.First(p => p.Date.DayOfWeek == DayOfWeek.Monday).Value;
        var sunday = forecast.Points.First(p => p.Date.DayOfWeek == DayOfWeek.Sunday).Value;
        Assert.True(monday > sunday + 10, $"Monday {monday:0.0} should be far above Sunday {sunday:0.0}");
        Assert.True(forecast.BacktestMape < 0.15, $"MAPE was {forecast.BacktestMape:0.000}");
    }

    [Fact]
    public void A_steadily_growing_series_is_given_to_ssa()
    {
        // A weekday average always lags a trend; SSA can follow it.
        var history = Weekly(150).Select((p, i) => p with { Value = p.Value + i * 0.5 }).ToList();

        var forecast = _forecaster.Forecast(history, 14);

        Assert.Equal(ForecastMethod.Ssa, forecast.Method);
    }

    [Fact]
    public void A_series_that_only_repeats_weekly_keeps_the_simple_average()
    {
        var forecast = _forecaster.Forecast(Weekly(120), 14);

        Assert.Equal(ForecastMethod.SeasonalNaive, forecast.Method);
        Assert.Equal(0, forecast.BacktestMape!.Value, 6);
    }

    [Fact]
    public void Forecasts_and_their_bounds_are_never_negative()
    {
        var random = new Random(3);
        var history = Enumerable.Range(0, 90)
            .Select(i => new DailyPoint(new DateOnly(2026, 1, 1).AddDays(i), random.Next(0, 3))).ToList();

        var forecast = _forecaster.Forecast(history, 14);

        Assert.All(forecast.Points, p => Assert.True(p.Lower >= 0 && p.Lower <= p.Value && p.Value <= p.Upper));
    }

    [Fact]
    public void No_history_gives_no_forecast() => Assert.Empty(_forecaster.Forecast([], 14).Points);

    [Fact]
    public void Percentage_error_ignores_days_without_activity() =>
        Assert.Equal(0.25, DemandForecaster.MeanAbsolutePercentageError([(10, 12.5), (0, 4), (20, 15)])!.Value, 6);

    [Fact]
    public void A_sudden_jump_in_consumption_is_detected()
    {
        var random = new Random(5);
        var history = Enumerable.Range(0, 90)
            .Select(i => new DailyPoint(new DateOnly(2026, 1, 1).AddDays(i), 3 + random.Next(0, 3))).ToList();
        history[87] = history[87] with { Value = 35 };

        var spikes = new ConsumptionSpikeDetector(NullLogger<ConsumptionSpikeDetector>.Instance).DetectSpikes(history);

        Assert.Contains(spikes, s => s.Date == history[87].Date);
    }

    [Fact]
    public void Ordinary_consumption_raises_no_spikes()
    {
        var spikes = new ConsumptionSpikeDetector(NullLogger<ConsumptionSpikeDetector>.Instance).DetectSpikes(Weekly(90));

        Assert.Empty(spikes);
    }
}

public class SlotRecommenderTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 6, 0, 0, DateTimeKind.Utc);

    private readonly SlotRecommender _recommender = new(Options.Create(new RecommendationWeights()));

    private static SlotCandidate Candidate(
        double hoursAhead, int affiliation = 1, double load = 0.5, double rating = 4, double? delay = 10)
    {
        var start = Now.AddHours(hoursAhead);
        return new SlotCandidate(new AvailableSlot(affiliation, start, start.AddMinutes(20), 1, 1), "UTC",
            affiliation, "Dr. Test", 1, "Test Hospital", rating, 20, 4, 20, 40, load, delay);
    }

    [Fact]
    public void All_else_equal_the_sooner_slot_wins()
    {
        var ranked = _recommender.Rank([Candidate(100), Candidate(5)], TimeOfDayPreference.Any, Now, 2);

        Assert.Equal(Now.AddHours(5), ranked[0].Candidate.Slot.StartUtc);
        Assert.Contains("Earliest available", ranked[0].Reasons);
    }

    [Fact]
    public void The_preferred_time_of_day_is_favoured()
    {
        // 09:00 today against 15:00 today.
        var ranked = _recommender.Rank([Candidate(3), Candidate(9)], TimeOfDayPreference.Afternoon, Now, 2);

        Assert.Equal(15, ranked[0].Candidate.Slot.StartUtc.Hour);
        Assert.Contains("Matches your afternoon preference", ranked[0].Reasons);
    }

    [Fact]
    public void A_quieter_day_beats_a_crowded_one()
    {
        var ranked = _recommender.Rank(
            [Candidate(26, affiliation: 1, load: 0.95), Candidate(26, affiliation: 2, load: 0.1)],
            TimeOfDayPreference.Any, Now, 2);

        Assert.Equal(2, ranked[0].Candidate.Slot.AffiliationId);
    }

    [Fact]
    public void The_shortlist_is_spread_across_days()
    {
        var sameDay = Enumerable.Range(0, 6).Select(i => Candidate(3 + i * 0.5));
        var nextDay = new[] { Candidate(27), Candidate(28) };

        var ranked = _recommender.Rank(sameDay.Concat(nextDay).ToList(), TimeOfDayPreference.Any, Now, 4);

        Assert.Equal(2, ranked.GroupBy(r => r.Candidate.Slot.StartUtc.Date).Max(g => g.Count()));
    }

    [Fact]
    public void Every_suggestion_explains_itself()
    {
        var ranked = _recommender.Rank(
            [Candidate(2), Candidate(200, rating: 2, load: 0.9, delay: 40)], TimeOfDayPreference.Any, Now, 2);

        Assert.All(ranked, r => Assert.NotEmpty(r.Reasons));
    }
}

public class DigestPrivacyTests
{
    [Fact]
    public void What_is_sent_to_the_language_model_carries_no_names()
    {
        var insights = new HospitalInsights("Secret Hospital", 10, 12, 11, 0.1, 0.05, 0.5, 2, [],
            [], [new DoctorUtilisation("Dr. Jane Private", "Dermatology", 5, 10)],
            [new DepartmentDemand("Dermatology", 10, 20, 9)], [new ItemUsage("Mupirocin", "Ointment", 5, 4, 0, 30)],
            [
                new Bottleneck(BottleneckKind.DoctorFullyBooked, AlertSeverity.Warning, "Dermatology",
                    "Dr. Jane Private is 95% booked for the next 7 days.", "Open an extra session.", NamesPerson: true),
                new Bottleneck(BottleneckKind.DemandOverCapacity, AlertSeverity.Critical, "Dermatology",
                    "Expected demand in Dermatology is 110% of places.", "Add a session."),
            ]);

        var json = InsightsService.Anonymise(insights);

        Assert.DoesNotContain("Secret Hospital", json);
        Assert.DoesNotContain("Jane", json);
        Assert.Contains("Doctor 1", json);
        Assert.Contains("Mupirocin", json);
        Assert.Contains("DoctorFullyBooked", json);
        Assert.Contains("110%", json);
    }
}
