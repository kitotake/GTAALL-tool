namespace GtaAll.Core.Resources;

/// <summary>Statistiques du cache, pour l'affichage (barre d'état) et les tests.</summary>
public sealed record CacheStats(int Entries, long Bytes, long Budget, long Hits, long Misses)
{
    public double HitRate => Hits + Misses == 0 ? 0 : (double)Hits / (Hits + Misses);
}

/// <summary>
/// Cache mémoire LRU à budget d'octets, partagé par tous les modules (images décodées, audio décodé, textes…).
/// Un élément plus gros que le budget n'est pas mémorisé. Sûr entre threads.
/// </summary>
public sealed class ResourceCache
{
    private readonly object _lock = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _map = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _lru = new();
    private long _bytes, _budget, _hits, _misses;

    private sealed record Entry(string Key, object Value, long Cost);

    public ResourceCache(long budgetBytes = 256L << 20) => _budget = Math.Max(0, budgetBytes);

    public long Budget
    {
        get { lock (_lock) return _budget; }
        set { lock (_lock) { _budget = Math.Max(0, value); Trim(); } }
    }

    public bool TryGet<T>(string key, out T value) where T : class
    {
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node) && node.Value.Value is T t)
            {
                _lru.Remove(node); _lru.AddFirst(node);
                _hits++; value = t; return true;
            }
            _misses++; value = null!; return false;
        }
    }

    public void Put(string key, object value, long cost)
    {
        cost = Math.Max(0, cost);
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var old)) { _bytes -= old.Value.Cost; _lru.Remove(old); _map.Remove(key); }
            if (cost > _budget) return;
            _map[key] = _lru.AddFirst(new Entry(key, value, cost));
            _bytes += cost;
            Trim();
        }
    }

    /// <summary>Retourne la valeur en cache ou la calcule (hors verrou : deux threads peuvent calculer en même temps, le dernier gagne).</summary>
    public T GetOrAdd<T>(string key, Func<T> factory, Func<T, long> cost) where T : class
    {
        if (TryGet<T>(key, out var v)) return v;
        var created = factory();
        Put(key, created, cost(created));
        return created;
    }

    public void Clear() { lock (_lock) { _map.Clear(); _lru.Clear(); _bytes = 0; } }

    /// <summary>Retire toutes les entrées dont la clé commence par <paramref name="prefix"/> (ex. un conteneur modifié).</summary>
    public int RemoveByPrefix(string prefix)
    {
        lock (_lock)
        {
            var keys = _map.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            foreach (var k in keys) { var n = _map[k]; _bytes -= n.Value.Cost; _lru.Remove(n); _map.Remove(k); }
            return keys.Count;
        }
    }

    public CacheStats Stats { get { lock (_lock) return new(_map.Count, _bytes, _budget, _hits, _misses); } }

    private void Trim()
    {
        while (_bytes > _budget && _lru.Last is { } last)
        {
            _bytes -= last.Value.Cost; _map.Remove(last.Value.Key); _lru.RemoveLast();
        }
    }
}
