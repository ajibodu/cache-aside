using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CacheAside.Internal.Keys;

/// <summary>
/// Builds the cache key for one annotated method: <c>prefix:serviceValue1...:argValue1:argValue2...</c>.
/// The prefix already includes the cache's keyPrefix; it was joined at startup.
/// With a tag, the tag's current version goes right after the prefix: <c>prefix:version:argValue1...</c>.
/// </summary>
internal sealed class CacheKeyTemplate(string prefix, ServiceKeyPart[] serviceParts, KeyPart[] parts, string? tagKey = null)
{
    /// <summary>Where the tag's current version is stored, e.g. <c>myapp:tag:accounts</c>. Null when there's no tag.</summary>
    public string? TagKey { get; } = tagKey;

    /// <summary>The services this key reads from ([CacheKeyFrom&lt;T&gt;]), checked against registrations at startup.</summary>
    public IEnumerable<Type> ServiceTypes => serviceParts.Select(p => p.ServiceType);

    public string Build(object?[] args, IServiceProvider services)
    {
        if (serviceParts.Length > 0)
        {
            var sb = new StringBuilder(prefix);
            foreach (var part in serviceParts) sb.Append(':').Append(Format(part.GetValue(services)));
            foreach (var part in parts) sb.Append(':').Append(Format(part.GetValue(args)));
            return sb.ToString();
        }

        switch (parts.Length)
        {
            case 0:
                return prefix;
            case 1:
                return string.Concat(prefix, ":", Format(parts[0].GetValue(args)));
            default:
                var sb = new StringBuilder(prefix);
                foreach (var part in parts)
                {
                    sb.Append(':').Append(Format(part.GetValue(args)));
                }
                return sb.ToString();
        }
    }

    /// <summary>Puts the tag's version into a key from <see cref="Build"/>: <c>prefix:rest</c> becomes <c>prefix:version:rest</c>.</summary>
    public string WithVersion(string key, string version) =>
        string.Concat(prefix, ":", version, key.AsSpan(prefix.Length));

    /// <summary>Where a tag's version is stored: the cache's keyPrefix, then <c>tag:</c>, then the tag.</summary>
    public static string TagKeyFor(string cachePrefix, string tag) => cachePrefix + "tag:" + tag;

    /// <summary>
    /// The key <see cref="Build"/> gives for these values, for <see cref="ICacheEvictor"/>, which has the values
    /// themselves rather than arguments and services to read them from.
    /// </summary>
    public static string Compose(string prefix, IReadOnlyList<object?> values)
    {
        if (values.Count == 0) return prefix;
        var sb = new StringBuilder(prefix);
        foreach (var value in values) sb.Append(':').Append(Format(value));
        return sb.ToString();
    }

    private static string Format(object? value) => value switch
    {
        null => "null",
        string s => s,
        Enum e => e.ToString(),
        IFormattable f when IsScalar(value.GetType()) => f.ToString(null, CultureInfo.InvariantCulture),
        _ => JsonSerializer.Serialize(value, value.GetType()),
    };

    private static bool IsScalar(Type type) =>
        type.IsPrimitive || type == typeof(decimal) || type == typeof(Guid) ||
        type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan) ||
        type == typeof(DateOnly) || type == typeof(TimeOnly);
}
