using Microsoft.Extensions.Logging;
using SmartHospital.Application.Common;

namespace SmartHospital.Infrastructure.Services;

/// <summary>
/// In-memory publish/subscribe for a single server. Handlers run off the publisher's thread, so a
/// screen refreshing never slows down or breaks the operation that caused it.
/// </summary>
public sealed class InProcessRealtimeBus(ILogger<InProcessRealtimeBus> logger) : IRealtimeBus
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, List<Func<RealtimeEvent, Task>>> _topics = [];

    public IDisposable Subscribe(string topic, Func<RealtimeEvent, Task> handler)
    {
        lock (_gate)
        {
            if (!_topics.TryGetValue(topic, out var handlers)) _topics[topic] = handlers = [];
            handlers.Add(handler);
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                if (!_topics.TryGetValue(topic, out var handlers)) return;
                handlers.Remove(handler);
                if (handlers.Count == 0) _topics.Remove(topic);
            }
        });
    }

    public void Publish(string topic, RealtimeEvent realtimeEvent)
    {
        Func<RealtimeEvent, Task>[] handlers;
        lock (_gate)
        {
            if (!_topics.TryGetValue(topic, out var list)) return;
            handlers = [.. list];
        }

        foreach (var handler in handlers) _ = Task.Run(() => DeliverAsync(topic, handler, realtimeEvent));
    }

    private async Task DeliverAsync(string topic, Func<RealtimeEvent, Task> handler, RealtimeEvent realtimeEvent)
    {
        try
        {
            await handler(realtimeEvent);
        }
        catch (ObjectDisposedException)
        {
            // The screen closed while the event was on its way.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "A live-update handler for {Topic} failed", topic);
        }
    }

    private sealed class Subscription(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}

/// <summary>Development stand-in for a mail provider: messages go to the log.</summary>
public class LoggingEmailSender(ILogger<LoggingEmailSender> logger) : IAppEmailSender
{
    public Task SendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Email to {Recipient}: {Subject} — {Body}", toEmail, subject, body);
        return Task.CompletedTask;
    }
}
