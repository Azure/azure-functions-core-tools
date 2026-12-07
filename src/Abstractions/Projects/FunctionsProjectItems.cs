// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections;
using System.Diagnostics.CodeAnalysis;

namespace Azure.Functions.Cli.Projects;

/// <summary>
/// Stores values associated with a Functions project host run.
/// </summary>
public sealed class FunctionsProjectItems : IReadOnlyDictionary<object, object>
{
    private readonly Dictionary<object, object> _items;

    /// <summary>
    /// Creates an empty item collection.
    /// </summary>
    public FunctionsProjectItems()
        => _items = [];

    /// <summary>
    /// Creates an item collection containing the supplied entries.
    /// </summary>
    public FunctionsProjectItems(FunctionsProjectItems items)
    {
        ArgumentNullException.ThrowIfNull(items);

        _items = items._items.ToDictionary();
    }

    /// <inheritdoc />
    public object this[object key] => _items[key];

    /// <inheritdoc />
    public IEnumerable<object> Keys => _items.Keys;

    /// <inheritdoc />
    public IEnumerable<object> Values => _items.Values;

    /// <inheritdoc />
    public int Count => _items.Count;

    /// <summary>
    /// Adds a value keyed by its declared type.
    /// </summary>
    public void Add<T>(T value) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(value);

        _items.Add(typeof(T), value);
    }

    /// <summary>
    /// Adds a value keyed by a string shared by the producer and consumer.
    /// </summary>
    public void Add(string key, object value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        _items.Add(key, value);
    }

    /// <summary>
    /// Gets the value registered for the specified type. Throws if no value is registered.
    /// </summary>
    public T Get<T>() where T : notnull
        => (T)_items[typeof(T)];

    /// <summary>
    /// Gets the value registered for the specified string key. Throws if no value is registered.
    /// </summary>
    public object Get(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        return _items[key];
    }

    /// <summary>
    /// Gets the value registered for the specified string key as the requested type. Throws if no
    /// value is registered or if the registered value is not assignable to <typeparamref name="T"/>.
    /// </summary>
    public T Get<T>(string key) where T : notnull
        => Get(key) is T item ? item : throw new InvalidOperationException($"The item registered for key '{key}' is not of type '{typeof(T)}'.");

    /// <summary>
    /// Tries to get the value registered for the specified type.
    /// </summary>
    public bool TryGet<T>([MaybeNullWhen(false)] out T value) where T : notnull
        => TryGetCore(typeof(T), out value);

    /// <summary>
    /// Returns false if the key is absent or its value is not assignable to the requested type.
    /// </summary>
    public bool TryGet<T>(string key, [MaybeNullWhen(false)] out T value) where T : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        return TryGetCore(key, out value);
    }

    /// <inheritdoc />
    public bool ContainsKey(object key)
        => _items.ContainsKey(key);

    /// <inheritdoc />
    public bool TryGetValue(object key, [MaybeNullWhen(false)] out object value)
        => _items.TryGetValue(key, out value);

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<object, object>> GetEnumerator()
        => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator()
        => GetEnumerator();

    private bool TryGetCore<T>(object key, [MaybeNullWhen(false)] out T value) where T : notnull
    {
        if (_items.TryGetValue(key, out object? item) && item is T typedValue)
        {
            value = typedValue;
            return true;
        }

        value = default;
        return false;
    }
}
