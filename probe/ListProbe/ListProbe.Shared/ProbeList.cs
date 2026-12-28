using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;

namespace ListProbe;

/// <summary>
///     A plain list for action 12. It raises k single adds or one reset, as the probe
///     asks, thus the table compares the two at any k.
/// </summary>
public sealed class ProbeList : IList, INotifyCollectionChanged
{
    private static readonly NotifyCollectionChangedEventArgs ResetEventArgs = new(NotifyCollectionChangedAction.Reset);

    private readonly List<object> items;

    public ProbeList(IEnumerable<object> items) => this.items = [.. items];

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public int Count => this.items.Count;

    public bool IsFixedSize => true;

    public bool IsReadOnly => true;

    public bool IsSynchronized => false;

    public object SyncRoot => this;

    public object? this[int index]
    {
        get => this.items[index];
        set => throw new NotSupportedException();
    }

    public void InsertWithEvents(int index, IReadOnlyList<object> added)
    {
        for (int position = 0; position < added.Count; position++)
        {
            this.items.Insert(index + position, added[position]);
            this.CollectionChanged?.Invoke(
                this,
                new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, added[position], index + position));
        }
    }

    public void InsertWithReset(int index, IReadOnlyList<object> added)
    {
        this.items.InsertRange(index, added);
        this.CollectionChanged?.Invoke(this, ResetEventArgs);
    }

    public int Add(object? value) => throw new NotSupportedException();

    public void Clear() => throw new NotSupportedException();

    public bool Contains(object? value) => value != null && this.items.Contains(value);

    public int IndexOf(object? value) => value == null ? -1 : this.items.IndexOf(value);

    public void Insert(int index, object? value) => throw new NotSupportedException();

    public void Remove(object? value) => throw new NotSupportedException();

    public void RemoveAt(int index) => throw new NotSupportedException();

    public void CopyTo(Array array, int index) => ((ICollection)this.items).CopyTo(array, index);

    public IEnumerator GetEnumerator() => this.items.GetEnumerator();
}
