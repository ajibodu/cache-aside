namespace CacheAside.Internal.Keys;

/// <summary>A tag's current version, shared by the caching proxies and <see cref="ICacheEvictor"/> so both build the same keys.</summary>
internal static class TagVersions
{
    /// <summary>Reads the tag's version from <paramref name="tagKey"/>, creating one if there is none.</summary>
    public static Task<string> GetOrCreateAsync(ICacheService cache, string tagKey) =>
        cache.GetOrCreateAsync(tagKey, static () => Task.FromResult(Guid.NewGuid().ToString("N")));
}
