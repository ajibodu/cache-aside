using CacheAside;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace CacheAside.Test;

public class TagTests
{
    public interface IAccountService
    {
        [Cacheable("account", 60, nameof(id), Tag = "accounts")]
        Task<int> GetAsync(string id);

        [Cacheable("plain", 60, nameof(id))]
        Task<int> GetUntaggedAsync(string id);

        [CacheEvict("account", nameof(id), Tag = "accounts")]
        Task UpdateAsync(string id);

        [CacheEvict(Tag = "accounts")]
        Task<int> ImportAsync();

        int Calls { get; }
    }

    public class AccountService : IAccountService
    {
        private int _calls;
        public int Calls => _calls;

        public Task<int> GetAsync(string id) => Task.FromResult(Interlocked.Increment(ref _calls));
        public Task<int> GetUntaggedAsync(string id) => Task.FromResult(Interlocked.Increment(ref _calls));
        public Task UpdateAsync(string id) => Task.CompletedTask;
        public Task<int> ImportAsync() => Task.FromResult(42);
    }

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddSingleton<IAccountService, AccountService>();
        services.AddAnnotationCaching(o => o.UseMemory());
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Clearing_a_tag_makes_every_entry_with_that_tag_miss()
    {
        using var provider = BuildProvider();
        var service = provider.GetRequiredService<IAccountService>();

        await service.GetAsync("A1");
        await service.GetAsync("A2");
        await service.GetUntaggedAsync("A1");
        service.Calls.Should().Be(3);

        (await service.ImportAsync()).Should().Be(42, "the method's result passes through");

        await service.GetAsync("A1");
        await service.GetAsync("A2");
        await service.GetUntaggedAsync("A1");
        service.Calls.Should().Be(5, "both tagged entries were cleared, the untagged one wasn't");
    }

    [Fact]
    public async Task Evicting_one_tagged_key_leaves_the_rest_of_the_tag()
    {
        using var provider = BuildProvider();
        var service = provider.GetRequiredService<IAccountService>();

        await service.GetAsync("A1");
        await service.GetAsync("A2");

        await service.UpdateAsync("A1");

        await service.GetAsync("A1");
        await service.GetAsync("A2");
        service.Calls.Should().Be(3, "only A1 was removed");
    }

    [Fact]
    public async Task Only_tagged_methods_store_a_tag_version()
    {
        using var provider = BuildProvider();
        var service = provider.GetRequiredService<IAccountService>();
        var memory = provider.GetRequiredService<IMemoryCache>();

        await service.GetUntaggedAsync("A1");
        memory.TryGetValue("plain:A1", out _).Should().BeTrue();
        memory.TryGetValue("tag:accounts", out _).Should().BeFalse();

        await service.GetAsync("A1");
        memory.TryGetValue("tag:accounts", out var version).Should().BeTrue();
        memory.TryGetValue($"account:{version}:A1", out _).Should().BeTrue();
    }

    public interface ITaggedWithoutDuration
    {
        [Cacheable("account", 0, nameof(id), Tag = "accounts")]
        Task<int> GetAsync(string id);
    }

    public class TaggedWithoutDuration : ITaggedWithoutDuration
    {
        public Task<int> GetAsync(string id) => Task.FromResult(1);
    }

    public interface IEvictWithoutTag
    {
        [CacheEvict]
        Task ClearAsync();
    }

    public class EvictWithoutTag : IEvictWithoutTag
    {
        public Task ClearAsync() => Task.CompletedTask;
    }

    [Fact]
    public void Tagged_cacheable_without_a_duration_fails_at_startup()
    {
        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddSingleton<ITaggedWithoutDuration, TaggedWithoutDuration>();

        var act = () => services.AddAnnotationCaching(o => o.UseMemory());

        act.Should().Throw<InvalidOperationException>().WithMessage("*tagged [Cacheable] needs a duration*");
    }

    [Fact]
    public void Evict_with_neither_key_nor_tag_fails_at_startup()
    {
        var services = new ServiceCollection();
        services.AddMemoryCache();
        services.AddSingleton<IEvictWithoutTag, EvictWithoutTag>();

        var act = () => services.AddAnnotationCaching(o => o.UseMemory());

        act.Should().Throw<InvalidOperationException>().WithMessage("*needs a key prefix, or a Tag*");
    }
}
