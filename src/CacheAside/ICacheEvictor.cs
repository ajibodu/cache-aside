namespace CacheAside;

/// <summary>
/// Removes cached entries from code, for when the values in the key are only known inside a method,
/// such as an id it looks up. Builds the same key that <see cref="CacheableAttribute"/> stored.
/// Registered by <c>AddAnnotationCaching</c>.
/// </summary>
/// <example>
/// <code>
/// [Cacheable("profile", 300, nameof(storeId))]
/// Task&lt;Profile&gt; GetProfileAsync(Guid storeId);
///
/// public async Task UpdateHoursAsync(Hours hours)
/// {
///     var storeId = await stores.FindStoreIdAsync(currentUser.Id);
///     await stores.SetHoursAsync(storeId, hours);
///     await cacheEvictor.EvictAsync("profile", storeId);   // removes profile:{storeId}
/// }
/// </code>
/// </example>
public interface ICacheEvictor
{
    /// <summary>
    /// Removes the entry that <c>[Cacheable(keyPrefix, ...)]</c> stored for these key values, from the default cache.
    /// </summary>
    /// <param name="keyPrefix">The <see cref="CacheableAttribute.KeyPrefix"/> of the cached method.</param>
    /// <param name="keyValues">
    /// The values in the key, in its order: <see cref="CacheKeyFromAttribute{TService}"/> values first (sorted by
    /// service type name, then member), then the key arguments in the order the attribute lists them.
    /// None for a method with no key arguments.
    /// </param>
    Task EvictAsync(string keyPrefix, params object?[] keyValues);

    /// <summary>
    /// Removes the entry that <c>[Cacheable(keyPrefix, ...)]</c> stored for these key values.
    /// Pass the same <paramref name="tag"/> and <paramref name="cache"/> as the attribute, or the key won't match.
    /// </summary>
    /// <param name="keyPrefix">The <see cref="CacheableAttribute.KeyPrefix"/> of the cached method.</param>
    /// <param name="keyValues">The values in the key, in its order; see <see cref="EvictAsync(string, object?[])"/>.</param>
    /// <param name="tag">The attribute's <see cref="CacheableAttribute.Tag"/>, if it has one.</param>
    /// <param name="cache">The attribute's <see cref="CacheableAttribute.Cache"/>, if it names one.</param>
    /// <exception cref="InvalidOperationException">No cache is configured under <paramref name="cache"/>.</exception>
    Task EvictAsync(string keyPrefix, object?[] keyValues, string? tag, string? cache = null);

    /// <summary>Same as <c>[CacheEvict(Tag = tag)]</c>: every entry with this tag misses from now on.</summary>
    /// <exception cref="InvalidOperationException">No cache is configured under <paramref name="cache"/>.</exception>
    Task ClearTagAsync(string tag, string? cache = null);
}
