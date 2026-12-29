using System.Collections.Concurrent;

namespace ZenPredicator;

internal sealed class BoundedShapeCache<TKey, TValue> where TKey : notnull
{
    private readonly Lock _gate = new();
    private readonly int _capacity;
    private int _currentCount;
    private volatile ConcurrentDictionary<TKey, TValue> _current = new();
    private volatile ConcurrentDictionary<TKey, TValue>? _previous;

    public BoundedShapeCache(int capacity = 2048)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
    }

    public int Count
    {
        get
        {
            lock (_gate) return _current.Count + (_previous?.Count ?? 0);
        }
    }

    public TValue GetOrAdd(TKey key, Func<TKey, TValue> factory) =>
        GetOrAdd(key, static (k, create) => create(k), factory);

    public TValue GetOrAdd<TArg>(TKey key, Func<TKey, TArg, TValue> factory, TArg state)
    {
        if (_current.TryGetValue(key, out var value) || _previous?.TryGetValue(key, out value) == true)
            return value;
        var candidate = factory(key, state);
        lock (_gate)
        {
            if (_current.TryGetValue(key, out value) || _previous?.TryGetValue(key, out value) == true)
                return value;
            if (_currentCount >= Math.Max(1, _capacity / 2))
            {
                _previous = _capacity == 1 ? null : _current;
                _current = new(1, Math.Max(1, _capacity / 2));
                _currentCount = 0;
            }
            _current.TryAdd(key, candidate);
            _currentCount++;
        }
        return candidate;
    }
}
