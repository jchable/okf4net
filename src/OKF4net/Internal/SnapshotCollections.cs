// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Collections;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace OKF4net.Internal;

/// <summary>Wraps a snapshot-owned list without exposing its backing storage through <see cref="ICollection.SyncRoot"/>.</summary>
internal sealed class SnapshotList<T>(IList<T> items) : ReadOnlyCollection<T>(items), ICollection
{
    internal new static readonly SnapshotList<T> Empty = new(Array.Empty<T>());

    object ICollection.SyncRoot => this;
}

/// <summary>
/// Keeps the snapshot-owned dictionary's order and comparer. The ordinary read-only
/// dictionary and its key and value collections return the writable dictionary as their synchronization root.
/// </summary>
internal sealed class SnapshotDictionary<TKey, TValue>(Dictionary<TKey, TValue> items) : IReadOnlyDictionary<TKey, TValue>
    where TKey : notnull
{
    internal static readonly SnapshotDictionary<TKey, TValue> Empty = new([]);

    public int Count => items.Count;

    public TValue this[TKey key] => items[key];

    public IEnumerable<TKey> Keys => items.Select(pair => pair.Key);

    public IEnumerable<TValue> Values => items.Select(pair => pair.Value);

    public bool ContainsKey(TKey key) => items.ContainsKey(key);

    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value) => items.TryGetValue(key, out value);

    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
