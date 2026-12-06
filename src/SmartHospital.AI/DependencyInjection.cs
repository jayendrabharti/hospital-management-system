using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SmartHospital.AI.Forecasting;
using SmartHospital.AI.Insights;
using SmartHospital.AI.Narration;
using SmartHospital.AI.Recommendation;
using SmartHospital.Application.Ai;

namespace SmartHospital.AI;

public static class DependencyInjection
{
    public static IServiceCollection AddSmartHospitalAi(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RecommendationWeights>(configuration.GetSection("Ai:Recommendation"));
        services.Configure<ClaudeOptions>(configuration.GetSection(ClaudeOptions.Section));

        services.AddSingleton<IForecaster, DemandForecaster>();
        services.AddSingleton<IAnomalyDetector, ConsumptionSpikeDetector>();
        services.AddSingleton<ISlotRecommender, SlotRecommender>();
        services.AddScoped<IInsightsAggregator, InsightsAggregator>();

        var hasKey = !string.IsNullOrWhiteSpace(configuration[$"{ClaudeOptions.Section}:ApiKey"])
                     || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"));
        if (hasKey) services.AddScoped<IInsightNarrator, ClaudeInsightNarrator>();
        else services.AddSingleton<IInsightNarrator, NullInsightNarrator>();

        return services;
    }
}
