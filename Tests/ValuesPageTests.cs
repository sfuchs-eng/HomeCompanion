using System.Collections.Concurrent;
using Bunit;
using HomeCompanion.Events;
using HomeCompanion.Values;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ValuesPage = HomeCompanion.Server.Components.Pages.Values;

namespace HomeCompanion.Tests;

public class ValuesPageTests
{
    [Test]
    public void ValuesPage_ShouldUpdateImmediately_WhenValueWrittenEventIsPublished()
    {
        using var context = new BunitContext();
        var eventBus = new TestPassThroughEventBus();
        var manager = new TestValuesManager();

        var container = new TestValuesContainer(
            CreateInitializedIntValue("ValueA", "Value A", eventBus, manager, initialValue: 10));

        context.Services.AddSingleton<IEventSubscriber>(eventBus);
        context.Services.AddSingleton<IValuesContainer>(container);

        var cut = context.Render<ValuesPage>();
        Assert.That(cut.Markup, Does.Contain("10"));

        container.Values[0].Write(21);

        // Flush the component dispatcher queue so the debounced event update can apply.
        cut.InvokeAsync(async () => await Task.Delay(300)).GetAwaiter().GetResult();
        cut.Render();
        Assert.That(cut.Markup, Does.Contain("21"));
    }

    [Test]
    public void ValuesPage_ShouldRefreshOnlyAffectedRows_WithoutFullContainerSweep()
    {
        using var context = new BunitContext();
        var eventBus = new TestPassThroughEventBus();
        var manager = new TestValuesManager();

        var first = CreateInitializedIntValue("ValueA", "Value A", eventBus, manager, initialValue: 10);
        var second = CreateInitializedIntValue("ValueB", "Value B", eventBus, manager, initialValue: 200);
        var container = new TestValuesContainer(first, second);

        context.Services.AddSingleton<IEventSubscriber>(eventBus);
        context.Services.AddSingleton<IValuesContainer>(container);

        var cut = context.Render<ValuesPage>();
        var baselineGetValuesCalls = container.GetValuesCalls;

        first.Write(11);

        // Flush the component dispatcher queue so the debounced event update can apply.
        cut.InvokeAsync(async () => await Task.Delay(300)).GetAwaiter().GetResult();
        cut.Render();
        Assert.That(cut.Markup, Does.Contain("11"));
        Assert.That(cut.Markup, Does.Contain("200"));

        Assert.That(
            container.GetValuesCalls,
            Is.EqualTo(baselineGetValuesCalls),
            "Container.GetValues should not be called for targeted event updates.");
    }

    private static ValueBase<int> CreateInitializedIntValue(
        string name,
        string label,
        IEventPublisher publisher,
        IValuesManager manager,
        int initialValue)
    {
        var value = new ValueBase<int>(NullLogger<ValueBase<int>>.Instance)
        {
            Name = name,
            Label = label,
        };

        value.Initialize(publisher, manager);
        value.Write(initialValue);
        return value;
    }

    private sealed class TestValuesContainer(params ValueBase<int>[] values) : IValuesContainer
    {
        private readonly ValueBase<int>[] _values = values;
        private int _getValuesCalls;

        public int GetValuesCalls => Volatile.Read(ref _getValuesCalls);
        public IReadOnlyList<ValueBase<int>> Values => _values;

        public IEnumerable<IValue> GetValues()
        {
            Interlocked.Increment(ref _getValuesCalls);
            return _values;
        }
    }

    private sealed class TestValuesManager : IValuesManager
    {
        private readonly HashSet<IValue> _registered = [];

        public void RegisterValue(IValue value)
        {
            _registered.Add(value);
        }

        public void UnregisterValue(IValue value)
        {
            _registered.Remove(value);
        }
    }

    private sealed class TestPassThroughEventBus : IEventSubscriber, IEventPublisher
    {
        private readonly ConcurrentDictionary<Type, List<Func<IEvent, CancellationToken, ValueTask>>> _handlersByType = [];

        public IDisposable Subscribe<T>(IEventHandler<T> handler) where T : IEvent
            => Subscribe<T>((evt, ct) => handler.HandleAsync(evt, ct));

        public IDisposable Subscribe<T>(EventHandlerDelegate<T> handler) where T : IEvent
        {
            var handlers = _handlersByType.GetOrAdd(typeof(T), static _ => []);
            Func<IEvent, CancellationToken, ValueTask> registration = (evt, ct) => handler((T)evt, ct);

            lock (handlers)
                handlers.Add(registration);

            return new Subscription(() =>
            {
                lock (handlers)
                    handlers.Remove(registration);
            });
        }

        public async ValueTask PublishAsync(IEvent @event, CancellationToken cancellationToken = default)
        {
            Type? type = @event.GetType();
            while (type is not null && type != typeof(object))
            {
                if (_handlersByType.TryGetValue(type, out var handlers))
                {
                    Func<IEvent, CancellationToken, ValueTask>[] snapshot;
                    lock (handlers)
                        snapshot = [.. handlers];

                    foreach (var handler in snapshot)
                        await handler(@event, cancellationToken);
                }

                type = type.BaseType;
            }
        }

        public void Publish(IEvent @event)
        {
            PublishAsync(@event, CancellationToken.None).GetAwaiter().GetResult();
        }

        private sealed class Subscription(Action unsubscribe) : IDisposable
        {
            private readonly Action _unsubscribe = unsubscribe;
            private int _disposed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;

                _unsubscribe();
            }
        }
    }
}
