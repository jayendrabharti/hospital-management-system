using Microsoft.Extensions.Logging;
using Microsoft.ML;
using Microsoft.ML.Transforms.TimeSeries;
using SmartHospital.Application.Ai;
using SmartHospital.Domain.Common;

namespace SmartHospital.AI.Forecasting;

/// <summary>
/// Two candidates compete for every series: singular spectrum analysis (ML.NET) and a day-of-week
/// average. SSA is used only where it predicted recent held-back days better, so a series never gets
/// the more elaborate model just because it is more elaborate. Short histories use the average.
/// </summary>
public class DemandForecaster(ILogger<DemandForecaster> logger) : IForecaster
{
    public const int MinimumDaysForSsa = 28;
    public const int BacktestDays = 14;
    private const int SelectionWindows = 2;
    private const int WeeksAveraged = 4;

    public SeriesForecast Forecast(IReadOnlyList<DailyPoint> history, int horizonDays)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(horizonDays);
        if (history.Count == 0) return new SeriesForecast(ForecastMethod.SeasonalNaive, [], null);

        var method = Choose(history);
        IReadOnlyList<ForecastPoint> points;
        try
        {
            points = Run(method, history, horizonDays);
        }
        catch (Exception ex) when (method == ForecastMethod.Ssa)
        {
            logger.LogWarning(ex, "SSA could not fit a {Days}-day series; using the weekday average", history.Count);
            method = ForecastMethod.SeasonalNaive;
            points = SeasonalAverage(history, horizonDays);
        }

        return new SeriesForecast(method, points, Backtest(history));
    }

    public static IReadOnlyList<ForecastPoint> SeasonalAverage(IReadOnlyList<DailyPoint> history, int horizonDays)
    {
        var last = history[^1].Date;
        var points = new List<ForecastPoint>(horizonDays);
        for (var ahead = 1; ahead <= horizonDays; ahead++)
        {
            var date = last.AddDays(ahead);
            var sample = history.Where(p => p.Date.DayOfWeek == date.DayOfWeek).TakeLast(WeeksAveraged)
                .Select(p => p.Value).ToList();
            if (sample.Count == 0) sample = history.TakeLast(7).Select(p => p.Value).ToList();

            var mean = sample.Average();
            var spread = sample.Count > 1
                ? Math.Sqrt(sample.Sum(v => (v - mean) * (v - mean)) / (sample.Count - 1))
                : Math.Sqrt(mean);
            points.Add(new ForecastPoint(date, mean, Math.Max(0, mean - 1.96 * spread), mean + 1.96 * spread));
        }

        return points;
    }

    /// <summary>Mean absolute percentage error over the days that had activity.</summary>
    public static double? MeanAbsolutePercentageError(IEnumerable<(double Actual, double Predicted)> pairs)
    {
        var errors = pairs.Where(p => p.Actual > 0).Select(p => Math.Abs(p.Actual - p.Predicted) / p.Actual).ToList();
        return errors.Count == 0 ? null : errors.Average();
    }

    /// <summary>Picks the model with the smaller total miss over up to two recent two-week windows.</summary>
    private ForecastMethod Choose(IReadOnlyList<DailyPoint> history)
    {
        var windows = Math.Min(SelectionWindows, (history.Count - MinimumDaysForSsa) / BacktestDays);
        if (windows < 1) return ForecastMethod.SeasonalNaive;

        try
        {
            double ssa = 0, average = 0;
            for (var window = 1; window <= windows; window++)
            {
                var cut = history.Count - BacktestDays * window;
                var training = history.Take(cut).ToList();
                var actual = history.Skip(cut).Take(BacktestDays).ToList();
                ssa += TotalMiss(actual, Ssa(training, BacktestDays));
                average += TotalMiss(actual, SeasonalAverage(training, BacktestDays));
            }

            return ssa < average ? ForecastMethod.Ssa : ForecastMethod.SeasonalNaive;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "SSA could not be evaluated on a {Days}-day series", history.Count);
            return ForecastMethod.SeasonalNaive;
        }
    }

    /// <summary>
    /// Error on the last two weeks of the whole procedure, model choice included, when it sees none of them.
    /// </summary>
    private double? Backtest(IReadOnlyList<DailyPoint> history)
    {
        var cut = history.Count - BacktestDays;
        if (cut < 7) return null;
        var training = history.Take(cut).ToList();
        try
        {
            var predicted = Run(Choose(training), training, BacktestDays);
            return MeanAbsolutePercentageError(history.Skip(cut).Zip(predicted, (a, p) => (a.Value, p.Value)));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not backtest a {Days}-day series", history.Count);
            return null;
        }
    }

    private static IReadOnlyList<ForecastPoint> Run(ForecastMethod method, IReadOnlyList<DailyPoint> history, int horizonDays) =>
        method == ForecastMethod.Ssa ? Ssa(history, horizonDays) : SeasonalAverage(history, horizonDays);

    private static double TotalMiss(IReadOnlyList<DailyPoint> actual, IReadOnlyList<ForecastPoint> predicted) =>
        actual.Zip(predicted, (a, p) => Math.Abs(a.Value - p.Value)).Sum();

    private static IReadOnlyList<ForecastPoint> Ssa(IReadOnlyList<DailyPoint> history, int horizonDays)
    {
        var ml = new MLContext(seed: 1);
        var data = ml.Data.LoadFromEnumerable(history.Select(p => new Observation { Value = (float)p.Value }));
        var window = history.Count >= 63 ? 14 : 7;
        var pipeline = ml.Forecasting.ForecastBySsa(
            outputColumnName: nameof(Projection.Forecast),
            inputColumnName: nameof(Observation.Value),
            windowSize: window,
            seriesLength: Math.Min(history.Count, window * 4),
            trainSize: history.Count,
            horizon: horizonDays,
            confidenceLevel: 0.95f,
            confidenceLowerBoundColumn: nameof(Projection.Lower),
            confidenceUpperBoundColumn: nameof(Projection.Upper));

        var engine = pipeline.Fit(data).CreateTimeSeriesEngine<Observation, Projection>(ml);
        var projection = engine.Predict();

        var last = history[^1].Date;
        return Enumerable.Range(0, horizonDays).Select(i =>
        {
            var value = projection.Forecast[i];
            if (!float.IsFinite(value)) throw new InvalidOperationException("SSA produced a non-finite value.");
            var clamped = Math.Max(0d, value);
            return new ForecastPoint(last.AddDays(i + 1), clamped,
                Math.Clamp(projection.Lower[i], 0d, clamped), Math.Max(clamped, projection.Upper[i]));
        }).ToList();
    }

    public sealed class Observation
    {
        public float Value { get; set; }
    }

    public sealed class Projection
    {
        public float[] Forecast { get; set; } = [];
        public float[] Lower { get; set; } = [];
        public float[] Upper { get; set; } = [];
    }
}
