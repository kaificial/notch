using System.Collections;

namespace Notch.Core.Collections;

/// <summary>
/// A read-only dictionary that compares by value (same keys, equal values, order doesn't matter), so settings records
/// with maps in them still compare by value too. See <see cref="EquatableList{T}"/>.
/// </summary>
public sealed class EquatableDictionary<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>, IEquatable<EquatableDictionary<TKey, TValue>>
    where TKey : notnull
{
    private readonly Dictionary<TKey, TValue> _items;

    public EquatableDictionary(IEnumerable<KeyValuePair<TKey, TValue>> items, IEqualityComparer<TKey>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = new Dictionary<TKey, TValue>(comparer);
        foreach (var (key, value) in items)
        {
            _items[key] = value;
        }
    }

#pragma warning disable CA1000 // Empty is how immutable collections usually do this (see ImmutableDictionary<,>.Empty).
    public static EquatableDictionary<TKey, TValue> Empty { get; } = new([]);
#pragma warning restore CA1000

    public int Count => _items.Count;

    public IEnumerable<TKey> Keys => _items.Keys;

    public IEnumerable<TValue> Values => _items.Values;

    public TValue this[TKey key] => _items[key];

    public bool ContainsKey(TKey key) => _items.ContainsKey(key);

    public bool TryGetValue(TKey key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out TValue value) => _items.TryGetValue(key, out value);

    /// <summary>A copy with <paramref name="key"/> set to <paramref name="value"/>.</summary>
    public EquatableDictionary<TKey, TValue> SetItem(TKey key, TValue value)
    {
        var copy = new Dictionary<TKey, TValue>(_items, _items.Comparer) { [key] = value };
        return new EquatableDictionary<TKey, TValue>(copy, _items.Comparer);
    }

    public bool Equals(EquatableDictionary<TKey, TValue>? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other.Count != Count)
        {
            return false;
        }

        foreach (var (key, value) in _items)
        {
            if (!other._items.TryGetValue(key, out var otherValue) || !EqualityComparer<TValue>.Default.Equals(value, otherValue))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as EquatableDictionary<TKey, TValue>);

    public override int GetHashCode()
    {
        // Order doesn't matter: XOR the hash of each entry.
        var hash = 0;
        foreach (var (key, value) in _items)
        {
            hash ^= HashCode.Combine(_items.Comparer.GetHashCode(key), value);
        }

        return hash;
    }

    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
}
