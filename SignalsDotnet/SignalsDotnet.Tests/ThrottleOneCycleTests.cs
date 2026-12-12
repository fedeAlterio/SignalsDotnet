using System.Collections.ObjectModel;
using FluentAssertions;
using R3;
using SignalsDotnet.Configuration;
using SignalsDotnet.Tests.Helpers;

namespace SignalsDotnet.Tests;

public class ThrottleOneCycleTests
{
    [Fact(Timeout = 20_000)]
    public async Task ThrottleOneCycleShouldNotNotifyInlineCalls()
    {
        await this.SwitchToMainThread();
        var subject = new Subject<int>();
        var totalNotifications = 0;
        using var subscription = subject.ThrottleOneCycle(SynchronizationContext.Current!)
                                        .Subscribe(_ => totalNotifications++);

        for (var i = 0; i < 1000; i++)
        {
            subject.OnNext(i);
        }

        totalNotifications.Should().Be(0);
        await Task.Yield();
        totalNotifications.Should().Be(1);
        await Task.Yield();
        totalNotifications.Should().Be(1);
    }

    [Fact(Timeout = 20_000)]
    public async Task ThrottleOneCycleShouldNotifyOnlyTheLastValue()
    {
        await this.SwitchToMainThread();
        var subject = new Subject<int>();
        var lastValue = -1;
        using var subscription = subject.ThrottleOneCycle(SynchronizationContext.Current!)
                                        .Subscribe(x => lastValue = x);

        for (var i = 0; i < 10; i++)
        {
            subject.OnNext(i);
        }

        await Task.Yield();
        lastValue.Should().Be(9);
    }

    [Fact]
    public void ThrottleOneCycleShouldPostOncePerCycle()
    {
        var context = new ManuallyPumpedSynchronizationContext();
        var subject = new Subject<int>();
        var values = new List<int>();
        using var subscription = subject.ThrottleOneCycle(context)
                                        .Subscribe(values.Add);

        for (var i = 0; i < 1000; i++)
        {
            subject.OnNext(i);
        }

        context.PendingCallbacks.Should().Be(1);
        context.RunPendingCallbacks();
        values.Should().Equal(999);

        subject.OnNext(1000);
        subject.OnNext(1001);
        context.PendingCallbacks.Should().Be(1);
        context.RunPendingCallbacks();
        values.Should().Equal(999, 1001);
    }

    [Fact]
    public void ThrottleOneCycleShouldCompleteAfterThePendingValue()
    {
        var context = new ManuallyPumpedSynchronizationContext();
        var subject = new Subject<int>();
        var events = new List<string>();
        using var subscription = subject.ThrottleOneCycle(context)
                                        .Subscribe(x => events.Add($"next {x}"), _ => events.Add("completed"));

        subject.OnNext(1);
        subject.OnCompleted();
        events.Should().BeEmpty();

        context.RunPendingCallbacks();
        events.Should().Equal("next 1", "completed");
    }

    [Fact]
    public void ThrottleOneCycleShouldNotEmitAfterDisposal()
    {
        var context = new ManuallyPumpedSynchronizationContext();
        var subject = new Subject<int>();
        var values = new List<int>();
        var subscription = subject.ThrottleOneCycle(context)
                                  .Subscribe(values.Add);

        subject.OnNext(1);
        subscription.Dispose();
        context.RunPendingCallbacks();

        values.Should().BeEmpty();
    }

    [Fact(Timeout = 20_000)]
    public async Task CollectionSignalThrottledOneCycleShouldNotifyOnceForManyAdds()
    {
        await this.SwitchToMainThread();
        var people = new CollectionSignal<ObservableCollection<int>>(collectionChangedConfiguration: config => config.ThrottleOneCycle(SynchronizationContext.Current!))
        {
            Value = []
        };

        var count = Signal.Computed(() => people.Value?.Count ?? 0);
        var notifications = 0;
        var lastCount = -1;
        using var subscription = count.Values.Subscribe(x =>
        {
            notifications++;
            lastCount = x;
        });
        notifications = 0;

        for (var i = 0; i < 100; i++)
        {
            people.Value!.Add(i);
        }

        notifications.Should().Be(0);
        await Task.Yield();
        notifications.Should().Be(1);
        lastCount.Should().Be(100);
    }
}

sealed class ManuallyPumpedSynchronizationContext : SynchronizationContext
{
    readonly Queue<(SendOrPostCallback callback, object? state)> _callbacks = new();

    public int PendingCallbacks => _callbacks.Count;

    public override void Post(SendOrPostCallback d, object? state) => _callbacks.Enqueue((d, state));

    public void RunPendingCallbacks()
    {
        while (_callbacks.TryDequeue(out var callback))
            callback.callback(callback.state);
    }
}
