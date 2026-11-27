using System.Collections.Concurrent;

namespace PortingKit.Addons.Porting;

/// <summary>Coordinates work that stages running side by side must not do at the same time.</summary>
/// <remarks>Game packs often sit on slow or failing drives, where parallel bursts of reads cost more than they save
/// and can knock the drive offline, so every export from a pack takes <see cref="RunAsync{T}"/> in turn. Shared caches
/// take a lock named after the entry they fill, so two models needing the same entry build it once.</remarks>
public static class PackReads
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Entries = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Runs one read of a game pack once no other is running.</summary>
    public static async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            return await work();
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Runs <paramref name="work"/> while holding the lock for one cache entry.</summary>
    public static async Task<T> ExclusiveAsync<T>(string entry, Func<Task<T>> work, CancellationToken token)
    {
        var gate = Entries.GetOrAdd(Path.GetFullPath(entry), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
            return await work();
        }
        finally
        {
            gate.Release();
        }
    }
}
