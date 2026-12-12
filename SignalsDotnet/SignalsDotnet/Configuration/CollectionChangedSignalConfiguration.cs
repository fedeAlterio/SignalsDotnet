using R3;

namespace SignalsDotnet.Configuration;

public delegate CollectionChangedSignalConfiguration CollectionChangedSignalConfigurationDelegate(CollectionChangedSignalConfiguration startConfiguration);

public record CollectionChangedSignalConfiguration(bool SubscribeWeakly, Func<Observable<Unit>, Observable<Unit>> CollectionChangedObservableMapper)
{
    public static CollectionChangedSignalConfiguration Default => new(true, static x => x);
}

public static class CollectionChangedSignalConfigurationExtensions
{
    public static CollectionChangedSignalConfiguration ThrottleOneCycle(this CollectionChangedSignalConfiguration @this, TimeProvider timeProvider)
    {
        return @this with { CollectionChangedObservableMapper = x => @this.CollectionChangedObservableMapper(x).ThrottleOneCycle(timeProvider) };
    }

    public static CollectionChangedSignalConfiguration ThrottleOneCycle(this CollectionChangedSignalConfiguration @this, SynchronizationContext synchronizationContext)
    {
        return @this with { CollectionChangedObservableMapper = x => @this.CollectionChangedObservableMapper(x).ThrottleOneCycle(synchronizationContext) };
    }
}
