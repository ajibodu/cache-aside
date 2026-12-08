using CacheAside.Internal.Keys;
using Castle.DynamicProxy;

namespace CacheAside.Internal.Plans;

/// <summary>[Cacheable] on a method returning <see cref="Task{T}"/>.</summary>
internal sealed class CacheablePlan<T>(
    int cacheSlot,
    CacheKeyTemplate key,
    TimeSpan? duration,
    bool cacheNull,
    Func<object, object?[], Task<T>> invoker) : CachePlan(cacheSlot, key)
{
    public override void Intercept(IInvocation invocation, ICacheService cache, IServiceProvider services)
    {
        // The real method runs only on a miss, called directly through a compiled delegate,
        // so the invocation is never touched after this method returns.
        var target = invocation.InvocationTarget!; // always set for interface proxies with a target
        var args = invocation.Arguments;

        string key;
        try
        {
            key = Key.Build(args, services);
        }
        catch (Exception ex)
        {
            // Fail like an async method would: through the returned task, without running the method.
            invocation.ReturnValue = Task.FromException<T>(ex);
            return;
        }

        invocation.ReturnValue = cacheNull
            ? GetOrCreateAsync(key, cache, target, args)
            : SkipNullAsync(key, cache, target, args);
    }

    /// <summary>
    /// A null result makes the factory throw instead of returning, so whichever cache runs the miss flow
    /// (the library's adapters or a custom ICacheService) treats it as a failed miss and stores nothing.
    /// </summary>
    private async Task<T> SkipNullAsync(string key, ICacheService cache, object target, object?[] args)
    {
        try
        {
            return await GetOrCreateAsync(key, cache, target, args, rejectNull: true).ConfigureAwait(false);
        }
        catch (NullResult)
        {
            return default!;
        }
    }

    private async Task<T> GetOrCreateAsync(string key, ICacheService cache, object target, object?[] args, bool rejectNull = false)
    {
        if (Key.TagKey != null) key = await AddTagVersionAsync(key, cache).ConfigureAwait(false);
        Func<Task<T>> factory = rejectNull
            ? async () =>
            {
                var value = await invoker(target, args).ConfigureAwait(false);
                return value is null ? throw new NullResult() : value;
            }
            : () => invoker(target, args);
        return await cache.GetOrCreateAsync(key, factory, duration).ConfigureAwait(false);
    }

    /// <summary>Aborts the cache's miss flow so that a null result is never written.</summary>
    private sealed class NullResult : Exception;
}
