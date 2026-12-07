using System.Collections.Concurrent;
using CacheAside;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CacheAside.Test;

/// <summary>ICacheEvictor: evicting from code, with the key values a method only knows once it runs.</summary>
public class CacheEvictorTests
{
    public enum Kind { Retail, Restaurant }

    public record Filter(string Name, int Size);

    public class UserContext
    {
        public string? StaffId { get; set; }
    }

    /// <summary>Remembers every key it stored and removed, so tests can check the evictor hits the exact key.</summary>
    public class RecordingCache : ICacheService
    {
        public ConcurrentDictionary<string, object?> Entries { get; } = new();
        public ConcurrentQueue<string> Removed { get; } = new();

        public async Task<T> GetOrCreateAsync<T>(string key, Func<Task<T>> factory, TimeSpan? duration = null)
        {
            if (Entries.TryGetValue(key, out var hit)) return (T)hit!;
            var value = await factory();
            Entries[key] = value;
            return value;
        }

        public Task RemoveAsync(string key)
        {
            Removed.Enqueue(key);
            Entries.TryRemove(key, out _);
            return Task.CompletedTask;
        }
    }

    public interface IProfileService
    {
        [Cacheable("profile", 60, nameof(storeId))]
        Task<int> GetAsync(Guid storeId);

        [Cacheable("search", 60, nameof(storeId), nameof(kind), nameof(page), nameof(since), nameof(filter), nameof(note))]
        Task<int> SearchAsync(Guid storeId, Kind kind, int page, DateTimeOffset since, Filter filter, string? note);

        [Cacheable("tagged", 60, nameof(id), Tag = "profiles")]
        Task<int> GetTaggedAsync(string id);

        [Cacheable("settings", 60)]
        Task<int> GetSettingsAsync();

        [Cacheable("mine", 60, nameof(page))]
        [CacheKeyFrom<UserContext>(nameof(UserContext.StaffId))]
        Task<int> GetMineAsync(int page);

        [Cacheable("shared-profile", 60, nameof(id), Cache = "shared")]
        Task<int> GetSharedAsync(string id);
    }

    public class ProfileService : IProfileService
    {
        private int _calls;
        public int Calls => _calls;
        private Task<int> Next() => Task.FromResult(Interlocked.Increment(ref _calls));

        public Task<int> GetAsync(Guid storeId) => Next();
        public Task<int> SearchAsync(Guid storeId, Kind kind, int page, DateTimeOffset since, Filter filter, string? note) => Next();
        public Task<int> GetTaggedAsync(string id) => Next();
        public Task<int> GetSettingsAsync() => Next();
        public Task<int> GetMineAsync(int page) => Next();
        public Task<int> GetSharedAsync(string id) => Next();
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly IServiceScope _scope;

        public Fixture()
        {
            var services = new ServiceCollection();
            services.AddSingleton<RecordingCache>();
            services.AddSingleton<SharedCache>();
            services.AddScoped<UserContext>();
            // Scoped: [CacheKeyFrom<UserContext>] reads a scoped service.
            services.AddScoped<IProfileService, ProfileService>();
            services.AddAnnotationCaching(o =>
            {
                o.UseCacheService<RecordingCache>(keyPrefix: "app:");
                o.AddCache("shared", c => c.UseCacheService<SharedCache>(keyPrefix: "shared:"));
            });
            _provider = services.BuildServiceProvider();
            _scope = _provider.CreateScope();
        }

        public IProfileService Service => _scope.ServiceProvider.GetRequiredService<IProfileService>();
        public ICacheEvictor Evictor => _scope.ServiceProvider.GetRequiredService<ICacheEvictor>();
        public RecordingCache Cache => _provider.GetRequiredService<RecordingCache>();
        public SharedCache Shared => _provider.GetRequiredService<SharedCache>();
        public UserContext User => _scope.ServiceProvider.GetRequiredService<UserContext>();

        public void Dispose()
        {
            _scope.Dispose();
            _provider.Dispose();
        }
    }

    public class SharedCache : RecordingCache;

    [Fact]
    public async Task Evicting_removes_the_entry_for_those_values_and_nothing_else()
    {
        using var f = new Fixture();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var first = await f.Service.GetAsync(a);
        var other = await f.Service.GetAsync(b);

        await f.Evictor.EvictAsync("profile", a);

        (await f.Service.GetAsync(a)).Should().NotBe(first, "the entry for a was removed, so the method ran again");
        (await f.Service.GetAsync(b)).Should().Be(other, "b's entry is untouched");
        f.Cache.Removed.Should().Equal($"app:profile:{a}");
    }

    [Fact]
    public async Task The_key_matches_what_Cacheable_stored_for_every_kind_of_value()
    {
        using var f = new Fixture();
        var storeId = Guid.NewGuid();
        var since = new DateTimeOffset(2026, 12, 8, 9, 30, 0, TimeSpan.FromHours(1));
        var filter = new Filter("shoes", 42);
        await f.Service.SearchAsync(storeId, Kind.Restaurant, 3, since, filter, null);
        var stored = f.Cache.Entries.Keys.Single();

        await f.Evictor.EvictAsync("search", storeId, Kind.Restaurant, 3, since, filter, null);

        f.Cache.Removed.Should().Equal(stored);
        f.Cache.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task A_tagged_entry_needs_the_tag_to_match()
    {
        using var f = new Fixture();
        var first = await f.Service.GetTaggedAsync("A1");

        await f.Evictor.EvictAsync("tagged", ["A1"]);
        (await f.Service.GetTaggedAsync("A1")).Should().Be(first, "without the tag the key has no version, so it misses the entry");

        await f.Evictor.EvictAsync("tagged", ["A1"], tag: "profiles");
        (await f.Service.GetTaggedAsync("A1")).Should().NotBe(first);
    }

    [Fact]
    public async Task Evicting_one_tagged_entry_leaves_the_rest_of_the_tag()
    {
        using var f = new Fixture();
        await f.Service.GetTaggedAsync("A1");
        var other = await f.Service.GetTaggedAsync("A2");

        await f.Evictor.EvictAsync("tagged", ["A1"], tag: "profiles");

        (await f.Service.GetTaggedAsync("A2")).Should().Be(other);
    }

    [Fact]
    public async Task Clearing_a_tag_makes_every_entry_with_it_miss()
    {
        using var f = new Fixture();
        var a1 = await f.Service.GetTaggedAsync("A1");
        var a2 = await f.Service.GetTaggedAsync("A2");
        var untagged = await f.Service.GetAsync(Guid.Empty);

        await f.Evictor.ClearTagAsync("profiles");

        (await f.Service.GetTaggedAsync("A1")).Should().NotBe(a1);
        (await f.Service.GetTaggedAsync("A2")).Should().NotBe(a2);
        (await f.Service.GetAsync(Guid.Empty)).Should().Be(untagged);
        f.Cache.Removed.Should().Equal("app:tag:profiles");
    }

    [Fact]
    public async Task A_method_with_no_key_arguments_is_evicted_by_its_prefix_alone()
    {
        using var f = new Fixture();
        var first = await f.Service.GetSettingsAsync();

        await f.Evictor.EvictAsync("settings");

        (await f.Service.GetSettingsAsync()).Should().NotBe(first);
        f.Cache.Removed.Should().Equal("app:settings");
    }

    [Fact]
    public async Task CacheKeyFrom_values_come_before_the_arguments()
    {
        using var f = new Fixture();
        f.User.StaffId = "S1";
        var first = await f.Service.GetMineAsync(2);

        await f.Evictor.EvictAsync("mine", "S1", 2);

        (await f.Service.GetMineAsync(2)).Should().NotBe(first);
        f.Cache.Removed.Should().Equal("app:mine:S1:2");
    }

    [Fact]
    public async Task A_named_cache_uses_its_own_store_and_key_prefix()
    {
        using var f = new Fixture();
        var first = await f.Service.GetSharedAsync("X");

        await f.Evictor.EvictAsync("shared-profile", ["X"], tag: null, cache: "shared");

        (await f.Service.GetSharedAsync("X")).Should().NotBe(first);
        f.Shared.Removed.Should().Equal("shared:shared-profile:X");
        f.Cache.Removed.Should().BeEmpty("the default cache wasn't touched");
    }

    [Fact]
    public async Task An_unknown_cache_name_fails_and_lists_the_caches()
    {
        using var f = new Fixture();

        var act = () => f.Evictor.EvictAsync("profile", [Guid.Empty], tag: null, cache: "sharde");

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*cache 'sharde' is not registered*'shared'*");
    }

    [Fact]
    public async Task An_empty_prefix_or_tag_is_rejected()
    {
        using var f = new Fixture();

        await f.Evictor.Invoking(e => e.EvictAsync("", 1)).Should().ThrowAsync<ArgumentException>();
        await f.Evictor.Invoking(e => e.EvictAsync("profile", [1], tag: "")).Should().ThrowAsync<ArgumentException>();
        await f.Evictor.Invoking(e => e.ClearTagAsync("")).Should().ThrowAsync<ArgumentException>();
    }
}
