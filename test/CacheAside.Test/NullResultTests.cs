using System.Collections.Concurrent;
using CacheAside;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CacheAside.Test;

/// <summary>
/// Null results aren't cached unless [Cacheable(CacheNull = true)], whichever way the cache is plugged in;
/// empty values always are.
/// </summary>
public class NullResultTests
{
    public interface ILookup
    {
        [Cacheable("lookup", 60, "id")]
        Task<string?> FindAsync(string id);

        [Cacheable("negative", 60, "id", CacheNull = true)]
        Task<string?> FindOrRememberMissAsync(string id);

        [Cacheable("list", 60, "id")]
        Task<List<string>> ListAsync(string id);

        int Calls { get; }
        string? Next { get; set; }
    }

    public class Lookup : ILookup
    {
        private int _calls;
        public int Calls => _calls;
        public string? Next { get; set; }

        public Task<string?> FindAsync(string id)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(Next);
        }

        public Task<string?> FindOrRememberMissAsync(string id) => FindAsync(id);

        public Task<List<string>> ListAsync(string id)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(new List<string>());
        }
    }

    /// <summary>A minimal cache with its own getOrCreate, standing in for HybridCache/FusionCache.</summary>
    public class ByteStore
    {
        public ConcurrentDictionary<string, byte[]> Entries { get; } = new();

        public async Task<byte[]> GetOrCreateAsync(string key, Func<Task<byte[]>> factory)
        {
            if (Entries.TryGetValue(key, out var hit)) return hit;
            var bytes = await factory(); // a throwing factory stores nothing
            Entries[key] = bytes;
            return bytes;
        }
    }

    public static TheoryData<string> Overloads => new() { "get-set-remove", "get-or-create", "cache-service" };

    private static (ServiceProvider Provider, ILookup Lookup, ByteStore Store) Build(string overload)
    {
        var store = new ByteStore();
        var services = new ServiceCollection();
        services.AddSingleton(store);
        services.AddSingleton(new StoreCacheService(store));
        services.AddSingleton<ILookup, Lookup>();
        services.AddAnnotationCaching(o =>
        {
            if (overload == "get-set-remove")
                o.UseCache<ByteStore>(
                    get: (s, key) => Task.FromResult(s.Entries.TryGetValue(key, out var v) ? v : null),
                    set: (s, key, value, _) => { s.Entries[key] = value; return Task.CompletedTask; },
                    remove: (s, key) => { s.Entries.TryRemove(key, out _); return Task.CompletedTask; });
            else if (overload == "cache-service")
                o.UseCacheService<StoreCacheService>();
            else
                o.UseCache<ByteStore>(
                    getOrCreate: (s, key, factory, _) => s.GetOrCreateAsync(key, factory),
                    remove: (s, key) => { s.Entries.TryRemove(key, out _); return Task.CompletedTask; });
        });
        var provider = services.BuildServiceProvider();
        return (provider, provider.GetRequiredService<ILookup>(), store);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Null_results_are_not_cached(string overload)
    {
        var (provider, service, store) = Build(overload);
        await using var _ = provider;

        (await service.FindAsync("1")).Should().BeNull();
        (await service.FindAsync("1")).Should().BeNull();

        service.Calls.Should().Be(2, "a null result is not stored, so the next call runs the method again");
        store.Entries.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Null_results_are_cached_when_the_method_opts_in(string overload)
    {
        var (provider, service, store) = Build(overload);
        await using var _ = provider;

        (await service.FindOrRememberMissAsync("1")).Should().BeNull();
        service.Next = "found";
        (await service.FindOrRememberMissAsync("1")).Should().BeNull("the miss is remembered until the entry expires");

        service.Calls.Should().Be(1);
        store.Entries.Should().ContainKey("negative:1");
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task A_value_that_appears_after_a_null_is_cached(string overload)
    {
        var (provider, service, _) = Build(overload);
        await using var __ = provider;

        await service.FindAsync("1");
        service.Next = "found";
        (await service.FindAsync("1")).Should().Be("found");
        (await service.FindAsync("1")).Should().Be("found");

        service.Calls.Should().Be(2);
    }

    [Theory]
    [MemberData(nameof(Overloads))]
    public async Task Empty_collections_are_cached(string overload)
    {
        var (provider, service, _) = Build(overload);
        await using var __ = provider;

        (await service.ListAsync("1")).Should().BeEmpty();
        (await service.ListAsync("1")).Should().BeEmpty();

        service.Calls.Should().Be(1);
    }

    /// <summary>A typed ICacheService over the same store: it only sees a factory that fails on null.</summary>
    public sealed class StoreCacheService(ByteStore store) : ICacheService
    {
        public async Task<T> GetOrCreateAsync<T>(string key, Func<Task<T>> factory, TimeSpan? duration = null)
        {
            var bytes = await store.GetOrCreateAsync(key, async () =>
                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(await factory()));
            return System.Text.Json.JsonSerializer.Deserialize<T>(bytes)!;
        }

        public Task RemoveAsync(string key)
        {
            store.Entries.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }
}
