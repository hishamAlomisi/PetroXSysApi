using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;

namespace PetroX.Api.Infrastructure.Backend;

/// <summary>Bounded, database-scoped, single-flight cache for reference reads only.</summary>
public sealed class BackendCache : IDisposable
{
    public static readonly string[] Families = ["accounts", "currencies", "pumps", "materials", "workers", "tanks", "settings", "permissions", "branches", "work-times", "account-groups", "user-groups", "reports"];
    private readonly MemoryCache memory;
    private readonly ConcurrentDictionary<string, Lazy<Task<object>>> inflight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> revisions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> loaded = new(StringComparer.Ordinal);
    private readonly TimeSpan lifetime;

    public BackendCache(IConfiguration configuration)
    {
        memory = new(new MemoryCacheOptions { SizeLimit = Math.Clamp(configuration.GetValue("Cache:MaximumEntries", 512), 32, 10000), TrackStatistics = true });
        lifetime = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("Cache:ReferenceSeconds", 300), 10, 3600));
    }

    public async Task<T> GetAsync<T>(string scope, string family, string key, Func<CancellationToken, Task<T>> load, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        var familyKey = scope + ":" + family;
        var revision = revisions.GetOrAdd(familyKey, 0);
        var cacheKey = familyKey + ":" + revision + ":" + typeof(T).FullName + ":" + key;
        if (memory.TryGetValue(cacheKey, out T? existing) && existing is not null) return existing;
        var pending = inflight.GetOrAdd(cacheKey, _ => new Lazy<Task<object>>(async () =>
        {
            // A disconnected caller must not cancel a load shared by other readers.
            // SQL connection/command timeouts still bound the database work.
            var value = await load(CancellationToken.None);
            if (value is null) throw new ApiException(5030, "تعذّر تحميل بيانات القائمة.", null, 503);
            if (revisions.GetOrAdd(familyKey, 0) == revision)
            {
                memory.Set(cacheKey, value, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = lifetime, Size = 1 });
                loaded[familyKey] = DateTimeOffset.UtcNow;
            }
            return value;
        }, LazyThreadSafetyMode.ExecutionAndPublication));
        var task = pending.Value;
        try { return (T)await task.WaitAsync(ct); }
        finally
        {
            if (task.IsCompleted) inflight.TryRemove(new KeyValuePair<string, Lazy<Task<object>>>(cacheKey, pending));
            else _ = task.ContinueWith(_ => inflight.TryRemove(new KeyValuePair<string, Lazy<Task<object>>>(cacheKey, pending)), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    public void Invalidate(string scope, IEnumerable<string> families)
    {
        foreach (var family in families.Distinct(StringComparer.Ordinal))
        {
            var familyKey = scope + ":" + family;
            revisions.AddOrUpdate(familyKey, 1, (_, current) => unchecked(current + 1));
            loaded.TryRemove(familyKey, out _);
        }
    }

    public IReadOnlyList<BackendCacheState> Status(string scope, IEnumerable<string>? families = null) =>
        (families ?? Families).Distinct(StringComparer.Ordinal).Select(family =>
        {
            var key = scope + ":" + family;
            return new BackendCacheState(family, revisions.GetOrAdd(key, 0), loaded.TryGetValue(key, out var at) ? at : null, (int)lifetime.TotalSeconds);
        }).ToArray();

    public void Dispose() => memory.Dispose();
}

public sealed record BackendCacheState(string Family, long Revision, DateTimeOffset? LoadedAt, int LifetimeSeconds);
