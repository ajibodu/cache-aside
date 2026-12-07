using CacheAside;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace CacheAside.IntegrationTest;

/// <summary>ICacheEvictor against a real Redis, through the UseCache(get, set, remove) delegates.</summary>
public class RedisCacheEvictorTests
{
    public record Profile(Guid StoreId, int Version);

    public interface IProfileStore
    {
        [Cacheable("it-evictor-profile", 60, "storeId")]
        Task<Profile> GetAsync(Guid storeId);

        [Cacheable("it-evictor-tagged", 60, "storeId", Tag = "it-evictor-profiles")]
        Task<Profile> GetTaggedAsync(Guid storeId);
    }

    public class ProfileStore : IProfileStore
    {
        private int _version;
        public Task<Profile> GetAsync(Guid storeId) => Task.FromResult(new Profile(storeId, Interlocked.Increment(ref _version)));
        public Task<Profile> GetTaggedAsync(Guid storeId) => Task.FromResult(new Profile(storeId, Interlocked.Increment(ref _version)));
    }

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IProfileStore, ProfileStore>();
        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(RedisFactAttribute.ConnectionString));
        services.AddAnnotationCaching(o => o.UseRedis(keyPrefix: "it:"));
        return services.BuildServiceProvider();
    }

    [RedisFact]
    public async Task Evicting_deletes_the_redis_key_that_Cacheable_wrote()
    {
        using var provider = BuildProvider();
        var store = provider.GetRequiredService<IProfileStore>();
        var evictor = provider.GetRequiredService<ICacheEvictor>();
        var db = provider.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var storeId = Guid.NewGuid();

        var first = await store.GetAsync(storeId);
        (await db.KeyExistsAsync($"it:it-evictor-profile:{storeId}")).Should().BeTrue();

        await evictor.EvictAsync("it-evictor-profile", storeId);

        (await db.KeyExistsAsync($"it:it-evictor-profile:{storeId}")).Should().BeFalse();
        (await store.GetAsync(storeId)).Version.Should().BeGreaterThan(first.Version);
    }

    [RedisFact]
    public async Task Evicting_a_tagged_entry_reads_the_tag_version_from_redis()
    {
        using var provider = BuildProvider();
        var store = provider.GetRequiredService<IProfileStore>();
        var evictor = provider.GetRequiredService<ICacheEvictor>();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        var firstA = await store.GetTaggedAsync(a);
        var firstB = await store.GetTaggedAsync(b);

        await evictor.EvictAsync("it-evictor-tagged", [a], tag: "it-evictor-profiles");

        (await store.GetTaggedAsync(a)).Version.Should().BeGreaterThan(firstA.Version);
        (await store.GetTaggedAsync(b)).Should().Be(firstB, "only a's entry was removed");
    }
}
