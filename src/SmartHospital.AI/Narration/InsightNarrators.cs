using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartHospital.Application.Ai;

namespace SmartHospital.AI.Narration;

public class ClaudeOptions
{
    public const string Section = "Ai:Claude";

    /// <summary>Leave empty to use the ANTHROPIC_API_KEY environment variable.</summary>
    public string? ApiKey { get; set; }
    /// <summary>Only for pointing at a gateway or a test double; empty means Anthropic's API.</summary>
    public string? BaseUrl { get; set; }
    public string Model { get; set; } = "claude-opus-5-5";
    public int MaxTokens { get; set; } = 16000;
}

/// <summary>Used when no API key is configured: the dashboards still work, without the written digest.</summary>
public class NullInsightNarrator : IInsightNarrator
{
    public bool IsAvailable => false;

    public Task<NarrationResult> SummariseAsync(string statisticsJson, CancellationToken cancellationToken = default) =>
        Task.FromResult(new NarrationResult(null, null, "The AI digest is not configured."));
}

/// <summary>Asks Claude to explain aggregated operational figures to a hospital administrator.</summary>
public class ClaudeInsightNarrator(IOptions<ClaudeOptions> options, ILogger<ClaudeInsightNarrator> logger)
    : IInsightNarrator
{
    private const string Instructions = """
        You write a short weekly operations digest for a hospital administrator, from aggregated statistics in JSON.
        The administrator uses it to decide where to look first on scheduling and stock.

        Write in plain English, in Markdown, using only "##" headings, "-" bullets and "**bold**".
        Use these sections: "## Headline" (two sentences), "## What changed", "## Risks to watch",
        and "## Suggested actions" (at most five).

        Base every statement on figures in the data and quote the figure. Where the data cannot explain why
        something happened, say so instead of guessing. Frame actions as suggestions for staff to review.
        Stay on operations: scheduling, waiting, attendance and stock. Leave clinical and prescribing
        judgements to clinicians.
        """;

    private readonly ClaudeOptions _options = options.Value;

    public bool IsAvailable => true;

    public async Task<NarrationResult> SummariseAsync(string statisticsJson, CancellationToken cancellationToken = default)
    {
        var client = new AnthropicClient();
        if (!string.IsNullOrWhiteSpace(_options.ApiKey)) client = new AnthropicClient { ApiKey = _options.ApiKey };
        if (!string.IsNullOrWhiteSpace(_options.BaseUrl)) client = (AnthropicClient)client.WithOptions(o => o with { BaseUrl = _options.BaseUrl });

        try
        {
            var response = await client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = _options.Model,
                MaxTokens = _options.MaxTokens,
                // A declined request is retried by the API on a fallback model within the same call.
                Betas = ["server-side-fallback-2026-07-01"],
                Fallbacks = new Default(),
                OutputConfig = new BetaOutputConfig { Effort = Effort.Medium },
                System = Instructions,
                Messages = [new BetaUserMessageParam { Content = statisticsJson }],
            }, cancellationToken);

            if (response.StopReason == "refusal")
                return new NarrationResult(null, null, "The model declined to write this digest.");

            var parts = new List<string>();
            foreach (var block in response.Content)
            {
                if (block.TryPickText(out var text)) parts.Add(text.Text);
            }

            var markdown = string.Join("\n", parts).Trim();
            if (markdown.Length == 0) return new NarrationResult(null, null, "The model returned an empty digest.");
            if (response.StopReason == "max_tokens") markdown += "\n\n- *The digest was cut off at the length limit.*";
            return new NarrationResult(markdown, response.Model.Raw(), null);
        }
        catch (AnthropicRateLimitException ex)
        {
            logger.LogWarning(ex, "Claude rate limit while writing the digest");
            return new NarrationResult(null, null, "The AI service is busy. Try again in a minute.");
        }
        catch (AnthropicApiException ex)
        {
            logger.LogError(ex, "Claude API error while writing the digest");
            return new NarrationResult(null, null, "The AI service rejected the request. Check the server log and API key.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not reach the AI service");
            return new NarrationResult(null, null, "Could not reach the AI service.");
        }
    }
}
