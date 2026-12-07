using CacheAside.Internal.Keys;

namespace CacheAside.Internal.Caches;

/// <summary>
/// <see cref="ICacheEvictor"/>: builds keys the way <see cref="CacheKeyTemplate"/> does for [Cacheable], from values
/// passed in rather than read from arguments, and removes them from the same caches the proxies use.
/// </summary>
internal sealed class CacheEvictor(CacheRegistry registry, CacheCatalog catalog) : ICacheEvictor
{
    public Task EvictAsync(string keyPrefix, params object?[] keyValues) => EvictAsync(keyPrefix, keyValues, tag: null);

    public async Task EvictAsync(string keyPrefix, object?[] keyValues, string? tag, string? cache = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(keyPrefix);
        ArgumentNullException.ThrowIfNull(keyValues);
        if (tag != null) ArgumentException.ThrowIfNullOrEmpty(tag);

        var (slot, cachePrefix) = catalog.ResolveAtRuntime(cache);
        var service = registry.Get(slot);
        var prefix = cachePrefix + keyPrefix;

        // Same layout as CacheKeyTemplate.WithVersion: the tag's version goes right after the prefix.
        if (tag != null)
        {
            var version = await TagVersions.GetOrCreateAsync(service, CacheKeyTemplate.TagKeyFor(cachePrefix, tag)).ConfigureAwait(false);
            prefix = string.Concat(prefix, ":", version);
        }

        await service.RemoveAsync(CacheKeyTemplate.Compose(prefix, keyValues)).ConfigureAwait(false);
    }

    public Task ClearTagAsync(string tag, string? cache = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);

        var (slot, cachePrefix) = catalog.ResolveAtRuntime(cache);
        return registry.Get(slot).RemoveAsync(CacheKeyTemplate.TagKeyFor(cachePrefix, tag));
    }
}
