using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartHospital.AI.Narration;

namespace SmartHospital.UnitTests;

/// <summary>
/// Runs the digest writer against a local stand-in for the API, so the request it builds and the way
/// it reads replies are checked without a key, a network or a bill.
/// </summary>
public class NarratorTests
{
    private static string Reply(string stopReason, string text) => JsonSerializer.Serialize(new
    {
        id = "msg_test", type = "message", role = "assistant", model = "claude-opus-5-5",
        content = new[] { new { type = "text", text } },
        stop_reason = stopReason, stop_sequence = (string?)null,
        usage = new { input_tokens = 10, output_tokens = 10 },
    });

    private static async Task<(SmartHospital.Application.Ai.NarrationResult Result, string Body, string Beta)> RunAsync(
        int status, string reply)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        using var server = new HttpListener();
        server.Prefixes.Add($"http://localhost:{port}/");
        server.Start();
        string body = "", beta = "";
        var serving = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                HttpListenerContext context;
                try { context = await server.GetContextAsync(); }
                catch (Exception) { return; }
                body = await new StreamReader(context.Request.InputStream).ReadToEndAsync();
                beta = context.Request.Headers["anthropic-beta"] ?? "";
                context.Response.StatusCode = status;
                context.Response.ContentType = "application/json";
                context.Response.Headers["x-should-retry"] = "false";
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(reply));
                context.Response.Close();
            }
        });

        var narrator = new ClaudeInsightNarrator(
            Options.Create(new ClaudeOptions { ApiKey = "test-key", BaseUrl = $"http://localhost:{port}" }),
            NullLogger<ClaudeInsightNarrator>.Instance);
        var result = await narrator.SummariseAsync("""{"appointments":12}""");
        server.Stop();
        await serving;
        return (result, body, beta);
    }

    [Fact]
    public async Task The_request_names_the_model_effort_and_fallback()
    {
        var (result, body, beta) = await RunAsync(200, Reply("end_turn", "## Headline\n- Fine"));

        Assert.Equal("## Headline\n- Fine", result.Markdown);
        Assert.Equal("claude-opus-5-5", result.Model);
        using var sent = JsonDocument.Parse(body);
        Assert.Equal("claude-opus-5-5", sent.RootElement.GetProperty("model").GetString());
        Assert.Equal("medium", sent.RootElement.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("default", sent.RootElement.GetProperty("fallbacks").GetString());
        Assert.Contains("server-side-fallback-2026-07-01", beta);
    }

    [Fact]
    public async Task A_refusal_produces_a_message_and_no_digest()
    {
        var (result, _, _) = await RunAsync(200, Reply("refusal", ""));

        Assert.Null(result.Markdown);
        Assert.Contains("declined", result.Error);
    }

    [Fact]
    public async Task An_api_error_is_reported_rather_than_thrown()
    {
        var (result, _, _) = await RunAsync(401,
            """{"type":"error","error":{"type":"authentication_error","message":"bad key"}}""");

        Assert.Null(result.Markdown);
        Assert.NotNull(result.Error);
    }
}
