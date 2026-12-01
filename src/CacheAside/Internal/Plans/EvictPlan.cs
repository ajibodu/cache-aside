using CacheAside.Internal.Keys;
using Castle.DynamicProxy;

namespace CacheAside.Internal.Plans;

/// <summary>
/// [CacheEvict] on a method returning <see cref="Task"/> or <see cref="Task{T}"/>: once the method succeeds,
/// removes its key, or with <c>clearTag</c> removes the tag's version so every entry with that tag stops matching.
/// </summary>
internal abstract class EvictPlanBase(int cacheSlot, CacheKeyTemplate key, bool clearTag) : CachePlan(cacheSlot, key)
{
    /// <summary>
    /// Built from the arguments as passed, before the method runs. If it can't be built, the method
    /// doesn't run either: running it without being able to evict would leave a stale entry behind.
    /// </summary>
    protected string BuildKey(IInvocation invocation, IServiceProvider services) =>
        clearTag ? Key.TagKey! : Key.Build(invocation.Arguments, services);

    protected async Task EvictAsync(string key, ICacheService cache)
    {
        if (Key.TagKey != null && !clearTag) key = await AddTagVersionAsync(key, cache).ConfigureAwait(false);
        await cache.RemoveAsync(key).ConfigureAwait(false);
    }
}

internal sealed class EvictPlan(int cacheSlot, CacheKeyTemplate key, bool clearTag) : EvictPlanBase(cacheSlot, key, clearTag)
{
    public override void Intercept(IInvocation invocation, ICacheService cache, IServiceProvider services)
    {
        string key;
        try
        {
            key = BuildKey(invocation, services);
        }
        catch (Exception ex)
        {
            invocation.ReturnValue = Task.FromException(ex);
            return;
        }
        invocation.Proceed();
        invocation.ReturnValue = EvictAfterAsync((Task)invocation.ReturnValue!, key, cache);
    }

    private async Task EvictAfterAsync(Task task, string key, ICacheService cache)
    {
        await task.ConfigureAwait(false);
        await EvictAsync(key, cache).ConfigureAwait(false);
    }
}

internal sealed class EvictPlan<T>(int cacheSlot, CacheKeyTemplate key, bool clearTag) : EvictPlanBase(cacheSlot, key, clearTag)
{
    public override void Intercept(IInvocation invocation, ICacheService cache, IServiceProvider services)
    {
        string key;
        try
        {
            key = BuildKey(invocation, services);
        }
        catch (Exception ex)
        {
            invocation.ReturnValue = Task.FromException<T>(ex);
            return;
        }
        invocation.Proceed();
        invocation.ReturnValue = EvictAfterAsync((Task<T>)invocation.ReturnValue!, key, cache);
    }

    private async Task<T> EvictAfterAsync(Task<T> task, string key, ICacheService cache)
    {
        var result = await task.ConfigureAwait(false);
        await EvictAsync(key, cache).ConfigureAwait(false);
        return result;
    }
}
