using Microsoft.Extensions.Options;
using SmartHospital.Application.Ai;
using SmartHospital.Domain.Common;

namespace SmartHospital.AI.Recommendation;

public class RecommendationWeights
{
    public double Soonness { get; set; } = 0.30;
    public double TimeMatch { get; set; } = 0.20;
    public double DoctorRating { get; set; } = 0.15;
    public double HospitalRating { get; set; } = 0.10;
    public double LowLoad { get; set; } = 0.15;
    public double Punctuality { get; set; } = 0.10;
}

/// <summary>A transparent weighted score: every suggestion can say why it was made.</summary>
public class SlotRecommender(IOptions<RecommendationWeights> options) : ISlotRecommender
{
    private const double HorizonDays = 14;
    private const double UnratedScore = 0.6;
    private const double WorstDelayMinutes = 30;
    private const int PerDoctorDay = 2;

    public IReadOnlyList<SlotRecommendation> Rank(
        IReadOnlyList<SlotCandidate> candidates, TimeOfDayPreference preference, DateTime nowUtc, int top)
    {
        if (candidates.Count == 0 || top <= 0) return [];

        var earliest = candidates.Min(c => c.Slot.StartUtc);
        var ranked = candidates
            .Select(c => (Candidate: c, Score: Score(c, preference, nowUtc)))
            .OrderByDescending(x => x.Score).ThenBy(x => x.Candidate.Slot.StartUtc);

        // Spread the shortlist out: five neighbouring times are not five choices.
        var perDay = new Dictionary<(int, DateOnly), int>();
        var chosen = new List<SlotRecommendation>();
        foreach (var (candidate, score) in ranked)
        {
            var key = (candidate.Slot.AffiliationId, DateOnly.FromDateTime(candidate.LocalStart));
            if (perDay.GetValueOrDefault(key) >= PerDoctorDay) continue;
            perDay[key] = perDay.GetValueOrDefault(key) + 1;
            chosen.Add(new SlotRecommendation(candidate, Math.Round(score, 4),
                Reasons(candidate, preference, nowUtc, earliest)));
            if (chosen.Count == top) break;
        }

        return chosen;
    }

    public double Score(SlotCandidate c, TimeOfDayPreference preference, DateTime nowUtc)
    {
        var w = options.Value;
        var soonness = 1 - Math.Clamp((c.Slot.StartUtc - nowUtc).TotalDays / HorizonDays, 0, 1);
        var time = preference == TimeOfDayPreference.Any ? 0.5 : Matches(c.LocalStart, preference) ? 1 : 0;
        var doctor = c.DoctorRatingCount == 0 ? UnratedScore : c.DoctorRating / 5;
        var hospital = c.HospitalRatingCount == 0 ? UnratedScore : c.HospitalRating / 5;
        var quiet = 1 - Math.Clamp(c.PredictedLoad, 0, 1);
        var punctual = c.AverageDelayMinutes is { } delay ? 1 - Math.Clamp(delay / WorstDelayMinutes, 0, 1) : UnratedScore;

        var total = w.Soonness + w.TimeMatch + w.DoctorRating + w.HospitalRating + w.LowLoad + w.Punctuality;
        if (total <= 0) return 0;
        return (w.Soonness * soonness + w.TimeMatch * time + w.DoctorRating * doctor
                + w.HospitalRating * hospital + w.LowLoad * quiet + w.Punctuality * punctual) / total;
    }

    public static bool Matches(DateTime localStart, TimeOfDayPreference preference) => preference switch
    {
        TimeOfDayPreference.Morning => localStart.Hour < 12,
        TimeOfDayPreference.Afternoon => localStart.Hour is >= 12 and < 17,
        TimeOfDayPreference.Evening => localStart.Hour >= 17,
        _ => true,
    };

    private static List<string> Reasons(SlotCandidate c, TimeOfDayPreference preference, DateTime nowUtc, DateTime earliest)
    {
        var reasons = new List<string>();
        if (c.Slot.StartUtc == earliest) reasons.Add("Earliest available");
        else if (c.Slot.StartUtc - nowUtc <= TimeSpan.FromDays(2)) reasons.Add("Within the next two days");
        if (preference != TimeOfDayPreference.Any && Matches(c.LocalStart, preference))
            reasons.Add($"Matches your {preference.ToString().ToLowerInvariant()} preference");
        if (c.PredictedLoad <= 0.35) reasons.Add("Quieter day, so a shorter wait is likely");
        if (c.AverageDelayMinutes is <= 8) reasons.Add("This session usually starts on time");
        if (c.DoctorRatingCount >= 3 && c.DoctorRating >= 4.3) reasons.Add($"Highly rated doctor ({c.DoctorRating:0.0}★)");
        if (c.HospitalRatingCount >= 3 && c.HospitalRating >= 4.3) reasons.Add($"Well-rated hospital ({c.HospitalRating:0.0}★)");
        if (reasons.Count == 0) reasons.Add("Good overall balance of time and quality");
        return reasons;
    }
}
