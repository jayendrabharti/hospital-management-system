using Microsoft.AspNetCore.Components;
using SmartHospital.Application.Common;

namespace SmartHospital.Web.Components.Shared;

/// <summary>A component that refreshes itself when the realtime bus reports a relevant change.</summary>
public abstract class LiveComponentBase : ComponentBase, IDisposable
{
    private readonly List<IDisposable> _subscriptions = [];
    private bool _queued;
    private bool _disposed;

    [Inject] protected IRealtimeBus Bus { get; set; } = default!;

    protected void Listen(string topic, Func<Task> reload, params RealtimeEventType[] types)
    {
        if (!RendererInfo.IsInteractive || _disposed) return;

        _subscriptions.Add(Bus.Subscribe(topic, async message =>
        {
            if (types.Length > 0 && !types.Contains(message.Type)) return;
            await InvokeAsync(async () =>
            {
                // One change raises several events; reload once for the burst.
                if (_queued) return;
                _queued = true;
                await Task.Delay(250);
                _queued = false;
                if (_disposed) return;
                try
                {
                    await reload();
                    StateHasChanged();
                }
                catch (Exception ex)
                {
                    await DispatchExceptionAsync(ex);
                }
            });
        }));
    }

    protected void StopListening()
    {
        _subscriptions.ForEach(s => s.Dispose());
        _subscriptions.Clear();
    }

    public virtual void Dispose()
    {
        _disposed = true;
        StopListening();
        GC.SuppressFinalize(this);
    }
}
