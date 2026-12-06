using Microsoft.Extensions.Logging;
using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.Transforms.TimeSeries;
using SmartHospital.Application.Ai;

namespace SmartHospital.AI.Forecasting;

/// <summary>
/// ML.NET SSA spike detection, kept only where the jump is also large in plain terms
/// compared with the same weekday in earlier weeks. That second test stops tiny counts raising alarms.
/// </summary>
public class ConsumptionSpikeDetector(ILogger<ConsumptionSpikeDetector> logger) : IAnomalyDetector
{
    public const int MinimumDays = 35;
    private const int PValueHistory = 30;
    private const double Confidence = 98;
    private const double MinimumRatio = 1.8;
    private const double MinimumExcess = 4;

    public IReadOnlyList<Spike> DetectSpikes(IReadOnlyList<DailyPoint> history)
    {
        if (history.Count < MinimumDays) return [];

        try
        {
            var ml = new MLContext(seed: 1);
            var data = ml.Data.LoadFromEnumerable(history.Select(p => new Observation { Value = (float)p.Value }));
            var model = ml.Transforms.DetectSpikeBySsa(
                    outputColumnName: nameof(Detection.Result),
                    inputColumnName: nameof(Observation.Value),
                    confidence: Confidence,
                    pvalueHistoryLength: PValueHistory,
                    trainingWindowSize: history.Count,
                    seasonalityWindowSize: 7,
                    side: AnomalySide.Positive)
                .Fit(data);

            var rows = ml.Data.CreateEnumerable<Detection>(model.Transform(data), reuseRowObject: false).ToList();
            var spikes = new List<Spike>();
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].Result[0] == 0) continue;
                var baseline = Baseline(history, i);
                var value = history[i].Value;
                if (value >= baseline * MinimumRatio && value - baseline >= MinimumExcess)
                    spikes.Add(new Spike(history[i].Date, value, baseline));
            }

            return spikes;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Spike detection failed on a {Days}-day series", history.Count);
            return [];
        }
    }

    /// <summary>Median of the same weekday over the previous eight weeks.</summary>
    private static double Baseline(IReadOnlyList<DailyPoint> history, int index)
    {
        var earlier = new List<double>();
        for (var i = index - 7; i >= 0 && earlier.Count < 8; i -= 7) earlier.Add(history[i].Value);
        if (earlier.Count == 0) return history[index].Value;
        earlier.Sort();
        var middle = earlier.Count / 2;
        return earlier.Count % 2 == 1 ? earlier[middle] : (earlier[middle - 1] + earlier[middle]) / 2;
    }

    public sealed class Observation
    {
        public float Value { get; set; }
    }

    public sealed class Detection
    {
        [VectorType(3)]
        public double[] Result { get; set; } = [];
    }
}
