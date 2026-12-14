using System.Collections.Concurrent;

namespace AuraIsland.Core.Events;

/// <summary>
/// Marker interface for strongly-typed events flowing through the Aura Island event bus.
/// </summary>
public interface IIslandEvent
{
    DateTimeOffset Timestamp { get; }
}

/// <summary>
/// Thread-safe, lightweight publish-subscribe event bus decoupling services, modules, and renderer.
/// </summary>
public interface IEventBus
{
    IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : class, IIslandEvent;
    void Publish<TEvent>(TEvent evt) where TEvent : class, IIslandEvent;
}

public sealed class EventBus : IEventBus
{
    private readonly ConcurrentDictionary<Type, List<Delegate>> _handlers = new();
    private readonly object _sync = new();

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : class, IIslandEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        Type eventType = typeof(TEvent);

        lock (_sync)
        {
            if (!_handlers.TryGetValue(eventType, out List<Delegate>? list))
            {
                list = [];
                _handlers[eventType] = list;
            }
            list.Add(handler);
        }

        return new Subscription(() => Unsubscribe(eventType, handler));
    }

    public void Publish<TEvent>(TEvent evt) where TEvent : class, IIslandEvent
    {
        ArgumentNullException.ThrowIfNull(evt);
        Type eventType = typeof(TEvent);

        Delegate[] snapshot;
        lock (_sync)
        {
            if (!_handlers.TryGetValue(eventType, out List<Delegate>? list) || list.Count == 0)
            {
                return;
            }
            snapshot = list.ToArray();
        }

        foreach (Delegate del in snapshot)
        {
            if (del is Action<TEvent> typed)
            {
                typed(evt);
            }
        }
    }

    private void Unsubscribe(Type eventType, Delegate handler)
    {
        lock (_sync)
        {
            if (_handlers.TryGetValue(eventType, out List<Delegate>? list))
            {
                list.Remove(handler);
            }
        }
    }

    private sealed class Subscription(Action onDispose) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                onDispose();
            }
        }
    }
}
