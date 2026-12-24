using R3;
using SignalsDotnet.Helpers;
using SignalsDotnet.Internals.Helpers;

namespace SignalsDotnet.Internals;

internal sealed class ComputedObservable<T> : Observable<T>
{
    readonly Func<CancellationToken, ValueTask<T>> _func;
    readonly Func<Optional<T>> _fallbackValue;
    readonly Func<Unit, Observable<Unit>?>? _scheduler;
    readonly ConcurrentChangeStrategy _concurrentChangeStrategy;
    readonly FlushOrder _flushOrder;

    public ComputedObservable(Func<CancellationToken, ValueTask<T>> func,
                              Func<Optional<T>> fallbackValue,
                              Func<Unit, Observable<Unit>?>? scheduler = null,
                              ConcurrentChangeStrategy concurrentChangeStrategy = default,
                              FlushOrder flushOrder = FlushOrder.WithComputations)
    {
        _func = func;
        _fallbackValue = fallbackValue;
        _scheduler = scheduler;
        _concurrentChangeStrategy = concurrentChangeStrategy;
        _flushOrder = flushOrder;
    }

    protected override IDisposable SubscribeCore(Observer<T> observer) => new Subscription(this, observer);

    sealed class Subscription : IDisposable
    {
        readonly ComputedObservable<T> _observable;
        readonly Observer<T> _observer;
        readonly CancellationTokenSource _disposed = new();
        DisposableBag _disconnectSubscription;

        readonly HashSet<INotifySignalChanged> _signalsRequested = new(ReferenceEqualityComparer<INotifySignalChanged>.Instance);
      
        readonly Dictionary<INotifySignalChanged, IDisposable> _signalSubscriptions = new(ReferenceEqualityComparer<INotifySignalChanged>.Instance);

        readonly SyncCompletionSource _signalChangedAwaitable = new();
        int _anySignalArrived;
        CancellationTokenSource? _cts;
        readonly Action<INotifySignalChanged> _onSignalRequested;
        readonly Action<Unit> _onSignalChanged;
        readonly Action<Unit> _setCompleted;
        readonly Action _flushSignalChanged;

        public Subscription(ComputedObservable<T> observable, Observer<T> observer)
        {
            _observable = observable;
            _observer = observer;
            _onSignalRequested = OnSignalRequested;
            _onSignalChanged = OnSignalChanged;
            _flushSignalChanged = FlushSignalChanged;
            _setCompleted = _signalChangedAwaitable.SetCompleted;
            WatchSignalsChanges();
        }

        void OnSignalRequested(INotifySignalChanged signal)
        {
            if (!_signalsRequested.Add(signal)) return;

            // Already subscribed from a previous compute and still a live dependency: keep it.
            if (_signalSubscriptions.ContainsKey(signal)) return;

            _signalSubscriptions[signal] = signal.FutureValues.Subscribe(_onSignalChanged);
        }

        void OnSignalChanged(Unit _)
        {
            if (Interlocked.CompareExchange(ref _anySignalArrived, 1, 0) == 1) return;

            if (BatchScope.IsActive)
            {
                BatchScope.Defer(_flushSignalChanged, _observable._flushOrder);
                return;
            }

            FlushSignalChanged();
        }

        void FlushSignalChanged()
        {
            _cts?.Cancel();
            if (_observable._scheduler?.Invoke(Unit.Default) is { } whenToRecompute)
            {
                whenToRecompute.Subscribe(_setCompleted)
                               .AddTo(ref _disconnectSubscription);
            }
            else
            {
                _signalChangedAwaitable.SetCompleted(Unit.Default);
            }
        }

        async void WatchSignalsChanges()
        {
            try
            {
                try
                {
                    var token = _disposed.Token;
                    using var _ = token.Register(static x => ((SyncCompletionSource)x!).SetCompleted(Unit.Default), _signalChangedAwaitable);
                    do
                    {
                        var result = await ComputeResult(token);
                        if (token.IsCancellationRequested) return;

                        if (result.TryGetValue(out var propertyValue))
                        {
                            _observer.OnNext(propertyValue);
                        }

                        await _signalChangedAwaitable;
                        _disconnectSubscription.Dispose();
                    } while (!token.IsCancellationRequested);
                }
                finally
                {
                    // It's okay to "double" dispose it
                    _disconnectSubscription.Dispose();
                }
            }
            catch
            {
                // Ignored
            }
        }

        async ValueTask<Optional<T>> ComputeResult(CancellationToken cancellationToken)
        {
            _signalsRequested.Clear();
            _signalChangedAwaitable.Reset();
            _anySignalArrived = 0;

            _disconnectSubscription = new();

            if (_observable._concurrentChangeStrategy == ConcurrentChangeStrategy.CancelCurrent)
            {
                _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cancellationToken = _cts.Token;
                _cts.AddTo(ref _disconnectSubscription);
            }
            else
            {
                _cts = null;
            }

            var signalRequestedSubscription = Signal.EnterTrackingScope(_onSignalRequested);

            try
            {
                T value;
                try
                {
                    value = await _observable._func(cancellationToken);
                }
                finally
                {
                    signalRequestedSubscription.Dispose();
                }

                DropStaleSignalSubscriptions();
                return new(value);
            }
            catch (OperationCanceledException)
            {
                return Optional<T>.Empty;
            }
            catch
            {
                try
                {
                    return _observable._fallbackValue();
                }
                catch
                {
                    return Optional<T>.Empty;
                }
            }
        }

        // Only dependencies that were not read by the compute that just finished are no longer
        // valid: dispose exactly those, leaving still-live dependencies subscribed untouched.
        void DropStaleSignalSubscriptions()
        {
            if (_signalSubscriptions.Count == _signalsRequested.Count) return;

            List<INotifySignalChanged>? stale = null;
            foreach (var subscribedSignal in _signalSubscriptions.Keys)
            {
                if (!_signalsRequested.Contains(subscribedSignal))
                    (stale ??= new()).Add(subscribedSignal);
            }

            if (stale is null) return;

            foreach (var signal in stale)
            {
                _signalSubscriptions[signal].Dispose();
                _signalSubscriptions.Remove(signal);
            }
        }

        public void Dispose()
        {
            _disposed.Cancel();
            _disposed.Dispose();

            foreach (var subscription in _signalSubscriptions.Values)
                subscription.Dispose();

            _signalSubscriptions.Clear();
        }
    }

}

internal sealed class ActionStub
{
    public static readonly Action Nop = () => { };
}