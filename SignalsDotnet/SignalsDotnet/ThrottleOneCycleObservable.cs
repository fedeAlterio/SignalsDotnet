using R3;

namespace SignalsDotnet;

public static class ThrottleOneCycleObservable
{
    public static Observable<T> ThrottleOneCycle<T>(this Observable<T> observable, TimeProvider timeProvider)
    {
        if (observable is null)
            throw new ArgumentNullException(nameof(observable));
        if (timeProvider is null)
            throw new ArgumentNullException(nameof(timeProvider));

        return new ThrottleOneCycleOnTimeProvider<T>(observable, timeProvider);
    }

    public static Observable<T> ThrottleOneCycle<T>(this Observable<T> observable, SynchronizationContext synchronizationContext)
    {
        if (observable is null)
            throw new ArgumentNullException(nameof(observable));
        if (synchronizationContext is null)
            throw new ArgumentNullException(nameof(synchronizationContext));

        return new ThrottleOneCycleOnSynchronizationContext<T>(observable, synchronizationContext);
    }
}

internal sealed class ThrottleOneCycleOnTimeProvider<T>(Observable<T> source, TimeProvider timeProvider) : Observable<T>
{
    protected override IDisposable SubscribeCore(Observer<T> observer) => source.Subscribe(new TimerThrottleOneCycleObserver(observer, timeProvider));

    sealed class TimerThrottleOneCycleObserver : ThrottleOneCycleObserver<T>
    {
        readonly ITimer _emissionTimer;

        public TimerThrottleOneCycleObserver(Observer<T> downstream, TimeProvider timeProvider) : base(downstream)
        {
            _emissionTimer = timeProvider.CreateTimer(static state => ((TimerThrottleOneCycleObserver)state!).EmitLatestValue(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        protected override void ScheduleEmission() => _emissionTimer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);

        protected override void DisposeCore() => _emissionTimer.Dispose();
    }
}

internal sealed class ThrottleOneCycleOnSynchronizationContext<T>(Observable<T> source, SynchronizationContext synchronizationContext) : Observable<T>
{
    protected override IDisposable SubscribeCore(Observer<T> observer) => source.Subscribe(new SynchronizationContextThrottleOneCycleObserver(observer, synchronizationContext));

    sealed class SynchronizationContextThrottleOneCycleObserver(Observer<T> downstream, SynchronizationContext synchronizationContext) : ThrottleOneCycleObserver<T>(downstream)
    {
        static readonly SendOrPostCallback EmitLatestValueCallback = static state => ((SynchronizationContextThrottleOneCycleObserver)state!).EmitLatestValue();

        protected override void ScheduleEmission() => synchronizationContext.Post(EmitLatestValueCallback, this);
    }
}

internal abstract class ThrottleOneCycleObserver<T>(Observer<T> downstream) : Observer<T>
{
    readonly object _gate = new();
    T _latestValue = default!;
    bool _isEmissionScheduled;
    Result? _pendingCompletion;

    protected override bool AutoDisposeOnCompleted => false;

    protected abstract void ScheduleEmission();

    protected override void OnNextCore(T value)
    {
        lock (_gate)
        {
            _latestValue = value;
            if (_isEmissionScheduled)
                return;

            _isEmissionScheduled = true;
        }

        ScheduleEmission();
    }

    protected override void OnErrorResumeCore(Exception error) => downstream.OnErrorResume(error);

    protected override void OnCompletedCore(Result result)
    {
        lock (_gate)
        {
            if (_isEmissionScheduled)
            {
                _pendingCompletion = result;
                return;
            }
        }

        CompleteDownstream(result);
    }

    protected void EmitLatestValue()
    {
        if (IsDisposed)
            return;

        T value;
        Result? completion;
        lock (_gate)
        {
            value = _latestValue;
            _latestValue = default!;
            _isEmissionScheduled = false;
            completion = _pendingCompletion;
        }

        downstream.OnNext(value);
        if (completion is { } result)
            CompleteDownstream(result);
    }

    void CompleteDownstream(Result result)
    {
        downstream.OnCompleted(result);
        Dispose();
    }
}
