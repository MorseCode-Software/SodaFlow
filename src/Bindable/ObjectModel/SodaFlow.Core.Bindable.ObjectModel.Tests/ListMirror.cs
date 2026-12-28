using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     A copy of a bindable list that only its events change, as a list control
///     keeps one. It also records each event as text.
/// </summary>
/// <remarks>
///     At each event, the copy applies the event and compares itself with the
///     list. The list applies each operation before its event, thus the two agree
///     at each event.
/// </remarks>
/// <typeparam name="T">The type of the items.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class ListMirror<T> : IDisposable
    where T : class
{
    private readonly IBindableList<T> rows;
    private readonly List<string> log = [];
    private readonly List<T> items;

    internal ListMirror(IBindableList<T> rows)
    {
        this.rows = rows;
        this.items = [.. rows];
        rows.CollectionChanged += this.OnCollectionChanged;
        rows.PropertyChanged += this.OnPropertyChanged;
    }

    /// <summary>Each event since the last <see cref="TakeLog" />, as text.</summary>
    internal IReadOnlyList<string> Log
    {
        get
        {
            lock (this.log)
            {
                return [.. this.log];
            }
        }
    }

    /// <summary>The number of events where the copy and the list did not agree.</summary>
    internal int Disagreements { get; private set; }

    /// <summary>The number of events that named an item or a position that the copy did not have.</summary>
    internal int IncorrectEvents { get; private set; }

    internal IReadOnlyList<T> Items => this.items;

    /// <summary>Gets the events since the last call, and clears them.</summary>
    internal IReadOnlyList<string> TakeLog()
    {
        lock (this.log)
        {
            List<string> taken = [.. this.log];
            this.log.Clear();

            return taken;
        }
    }

    /// <summary>Raised after the copy applied an event.</summary>
    internal event Action<NotifyCollectionChangedEventArgs>? Applied;

    public void Dispose()
    {
        this.rows.CollectionChanged -= this.OnCollectionChanged;
        this.rows.PropertyChanged -= this.OnPropertyChanged;
    }

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e) => this.Add(e.PropertyName ?? "null");

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                T added = Single(e.NewItems);
                this.Add($"Add {e.NewStartingIndex} {added}");

                if (e.NewStartingIndex < 0 || e.NewStartingIndex > this.items.Count)
                {
                    this.IncorrectEvents++;
                }
                else
                {
                    this.items.Insert(index: e.NewStartingIndex, item: added);
                }

                break;
            case NotifyCollectionChangedAction.Remove:
                T removed = Single(e.OldItems);
                this.Add($"Remove {e.OldStartingIndex} {removed}");

                if (!this.Holds(index: e.OldStartingIndex, item: removed))
                {
                    this.IncorrectEvents++;
                }
                else
                {
                    this.items.RemoveAt(e.OldStartingIndex);
                }

                break;
            case NotifyCollectionChangedAction.Move:
                T moved = Single(e.NewItems);
                this.Add($"Move {e.OldStartingIndex} {e.NewStartingIndex} {moved}");

                if (!this.Holds(index: e.OldStartingIndex, item: moved))
                {
                    this.IncorrectEvents++;
                }
                else
                {
                    this.items.RemoveAt(e.OldStartingIndex);
                    this.items.Insert(index: e.NewStartingIndex, item: moved);
                }

                break;
            case NotifyCollectionChangedAction.Replace:
                T replaced = Single(e.OldItems);
                T replacing = Single(e.NewItems);
                this.Add($"Replace {e.NewStartingIndex} {replaced} {replacing}");

                if (!this.Holds(index: e.NewStartingIndex, item: replaced))
                {
                    this.IncorrectEvents++;
                }
                else
                {
                    this.items[e.NewStartingIndex] = replacing;
                }

                break;
            case NotifyCollectionChangedAction.Reset:
                this.Add("Reset");
                this.items.Clear();
                this.items.AddRange(this.rows);

                break;
            default:
                throw new InvalidOperationException("An event of a bindable list has a known action.");
        }

        if (!this.items.SequenceEqual(this.rows))
        {
            this.Disagreements++;
        }

        this.Applied?.Invoke(e);
    }

    // ReSharper disable once MergeIntoPattern - A list pattern needs System.Index, which net472 does not have.
    private static T Single(System.Collections.IList? changed) =>
        changed is { Count: 1 } && changed[0] is T item
            ? item
            : throw new InvalidOperationException("An event of a bindable list names one item.");

    private bool Holds(int index, T item) =>
        index >= 0 && index < this.items.Count && ReferenceEquals(objA: this.items[index], objB: item);

    private void Add(string entry)
    {
        lock (this.log)
        {
            this.log.Add(entry);
        }
    }
}
