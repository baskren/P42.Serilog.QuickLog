using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;

namespace P42.Uno.Serilog.QuickLog.Internal;

/// <summary>
/// A list that any thread can change while others read it.  A change replaces the array, so an enumeration sees the
/// list as it was when it started.
/// </summary>
internal sealed class CopyOnWriteList<T>(params T[] items) : IList<T>
{
    private readonly Lock _lock = new();        // held by changes only
    private volatile T[] _items = [.. items];

    public int Count => _items.Length;

    public bool IsReadOnly => false;

    public T this[int index]
    {
        get => _items[index];
        set => Change(list => list[index] = value);
    }

    public int IndexOf(T item) => Array.IndexOf(_items, item);

    public bool Contains(T item) => IndexOf(item) >= 0;

    public void CopyTo(T[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public void Add(T item) => Change(list => list.Add(item));

    public void Insert(int index, T item) => Change(list => list.Insert(index, item));

    public void RemoveAt(int index) => Change(list => list.RemoveAt(index));

    public void Clear() => Change(list => list.Clear());

    public bool Remove(T item)
    {
        var isRemoved = false;
        Change(list => isRemoved = list.Remove(item));
        return isRemoved;
    }

    private void Change(Action<List<T>> change)
    {
        lock (_lock)
        {
            var list = new List<T>(_items);
            change(list);
            _items = [.. list];
        }
    }
}
