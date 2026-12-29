using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests the rule of the pair for the writes of a control, and the delay of the
///     selection. A box model answers in the raise, as each control that the
///     review ran does.
/// </summary>
public sealed class BindableSelectionRuleTests
{
#pragma warning disable CA1859 // The tests give the list as the type of the cell, and not as an array.
    private static IReadOnlyList<string?> List(params string?[] items) => items;
#pragma warning restore CA1859 // The tests give the list as the type of the cell, and not as an array.

    // A new list that does not hold the item of the box, with a new selection in the same
    // transaction. The box writes null in the raise of the list. That null stays out, and the
    // box then gets the new selection.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ANewListAndANewSelectionInOneTransactionEndAtTheNewSelection(bool listFirst)
    {
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        SelectorBox box = new(pair);

        Transaction.RunVoid(() =>
        {
            if (listFirst)
            {
                itemsCellSink.Send(List("c", "d"));
                selectedCellSink.Send("d");
            }
            else
            {
                selectedCellSink.Send("d");
                itemsCellSink.Send(List("c", "d"));
            }
        });

        await Assert.That(selectedCellSink.Sample()).IsEqualTo("d");
        await Assert.That(box.Shown).IsEqualTo("d");
    }

    // The same box and the same transaction on two separate values, as in 6.1.1. The null of the
    // box reaches the graph. This is the fault that the pair fixes.
    [Test]
    public async Task TwoSeparateValuesLoseTheNewSelection()
    {
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IOneWayBindableValue<IReadOnlyList<string?>> items =
            itemsCellSink.ToOneWayImpl(scheduler: BindingScheduler.Immediate);

        using ITwoWayBindableValue<string?> selected = selectedCellSink.ToTwoWayImpl(scheduler: BindingScheduler.Immediate);
        SelectorBox box = new(items: items, selected: selected);

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(List("c", "d"));
            selectedCellSink.Send("d");
        });

        await Assert.That(selectedCellSink.Sample()).IsNull();
        await Assert.That(box.Shown).IsNull();
    }

    [Test]
    public async Task ANullGoesToTheGraphWhereTheGraphsSelectionIsNotInItsList()
    {
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        SelectorBox box = new(pair);

        itemsCellSink.Send(List("c"));

        await Assert.That(selectedCellSink.Sample()).IsNull();
        await Assert.That(box.Shown).IsNull();
    }

    // Avalonia writes null for each new list, and then the old item where the new list holds it.
    // Where the graph keeps the old item, the null goes to the graph, and then the old item.
    [Test]
    public async Task ANullGoesToTheGraphWhereTheGraphsSelectionIsWhatThePairShowedBefore()
    {
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");
        List<string?> sent = [];

        using IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        using IListener listener = selectedCellSink.Updates().Listen(sent.Add);
        ResettingBox box = new(pair);

        itemsCellSink.Send(List("a", "b", "c"));

        string?[] expected = [null, "b"];

        await Assert.That(sent).IsEquivalentTo(expected);
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("b");
        await Assert.That(box.Shown).IsEqualTo("b");
    }

    // "Add d and select it" on Avalonia. The null and the old item of the box both stay out, and
    // the box then gets d. With two separate values, the graph ends at the old item.
    [Test]
    public async Task TheOldItemAgainStaysOutLikeANull()
    {
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");
        List<string?> sent = [];

        using IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        ResettingBox box = new(pair);
        using IListener listener = selectedCellSink.Updates().Listen(sent.Add);

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(List("a", "b", "d"));
            selectedCellSink.Send("d");
        });

        string?[] expected = ["d"];

        await Assert.That(sent).IsEquivalentTo(expected);
        await Assert.That(box.Shown).IsEqualTo("d");
    }

    [Test]
    public async Task APickOfADifferentItemInTheRaiseOfItemsGoesToTheGraph()
    {
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        // The user picks c while the list raises, as in a dialog that a handler of the list opens.
        // ReSharper disable once AccessToDisposedClosure - The handler runs in the transaction below, before the dispose.
        pair.Items.PropertyChanged += (_, _) => pair.Selected.Value = "c";

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(List("c", "d"));
            selectedCellSink.Send("d");
        });

        await Assert.That(selectedCellSink.Sample()).IsEqualTo("c");
    }

    [Test]
    public async Task AWriteOfTheGraphsSelectionInTheRaiseOfItemsGoesToTheGraph()
    {
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");
        List<string?> sent = [];

        using IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        // ReSharper disable once AccessToDisposedClosure - The handler runs in the transaction below, before the dispose.
        pair.Items.PropertyChanged += (_, _) => pair.Selected.Value = "d";
        using IListener listener = selectedCellSink.Updates().Listen(sent.Add);

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(List("c", "d"));
            selectedCellSink.Send("d");
        });

        string?[] expected = ["d", "d"];

        await Assert.That(sent).IsEquivalentTo(expected);
    }

    [Test]
    public async Task ACodeClearInAHandlerOfSelectedGoesToTheGraph()
    {
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("a");

        using IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        bool cleared = false;

        // ReSharper disable AccessToDisposedClosure - The handler runs in the send below, before the dispose.
        pair.Selected.PropertyChanged += (_, _) =>
        {
            if (!cleared && pair.Selected.Value == "b")
            {
                cleared = true;
                pair.Selected.Value = null;
            }
        };
        // ReSharper restore AccessToDisposedClosure

        selectedCellSink.Send("b");

        await Assert.That(selectedCellSink.Sample()).IsNull();
    }

    // The selection comes before its list. The box gets the selection only after the list, and
    // so does not refuse it.
    [Test]
    public async Task ASelectionWaitsForTheListThatHoldsIt()
    {
        SteppingScheduler scheduler = new();
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: scheduler);

        SelectorBox box = new(pair);

        selectedCellSink.Send("e");
        itemsCellSink.Send(List("d", "e"));

        // The refresh of the selection is first. It waits, and the pair shows what it showed.
        scheduler.RunOne();

        await Assert.That(box.Shown).IsEqualTo("b");
        await Assert.That(pair.Selected.Value).IsEqualTo("b");

        scheduler.RunAll();

        await Assert.That(selectedCellSink.Sample()).IsEqualTo("e");
        await Assert.That(box.Shown).IsEqualTo("e");
    }

    [Test]
    public async Task ADelayedSelectionIsRaisedOneTime()
    {
        SteppingScheduler scheduler = new();
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: scheduler);

        SelectorBox box = new(pair);
        int raises = 0;
        pair.Selected.PropertyChanged += (_, _) => raises++;

        selectedCellSink.Send("e");
        itemsCellSink.Send(List("d", "e"));
        scheduler.RunAll();

        await Assert.That(raises).IsEqualTo(1);
        await Assert.That(box.Shown).IsEqualTo("e");
    }

    [Test]
    public async Task ASelectionThatTheListOnTheScreenHoldsIsRaisedAtOnce()
    {
        SteppingScheduler scheduler = new();
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: scheduler);

        SelectorBox box = new(pair);

        selectedCellSink.Send("a");
        scheduler.RunOne();

        await Assert.That(box.Shown).IsEqualTo("a");
    }

    // No list comes, thus the selection does not wait. The box refuses it, as it refuses each item
    // that its list does not hold.
    [Test]
    public async Task ASelectionWithNoListComingIsRaisedAtOnce()
    {
        SteppingScheduler scheduler = new();
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        using IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: scheduler);

        SelectorBox box = new(pair);

        selectedCellSink.Send("z");
        scheduler.RunAll();

        await Assert.That(box.Shown).IsNull();
        await Assert.That(selectedCellSink.Sample()).IsNull();
    }

    [Test]
    public async Task ADisposeInARaiseOfItemsEndsTheWindowAndRaisesNoDelayedSelection()
    {
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("a", "b"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("b");

        IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: BindingScheduler.Immediate);

        SelectorBox box = new(pair);
        int raises = 0;
        pair.Selected.PropertyChanged += (_, _) => raises++;
        pair.Items.PropertyChanged += (_, _) => pair.Dispose();

        Transaction.RunVoid(() =>
        {
            itemsCellSink.Send(List("c", "d"));
            selectedCellSink.Send("d");
        });

        await Assert.That(raises).IsEqualTo(0);
        await Assert.That(box.Shown).IsNull();
    }

    // Another thread sends a new list and a valid selection in each transaction. The box writes
    // null in each raise of the list, because each list holds a new item only. The graph must
    // never hold that null. A test on the binding thread and a send after it, in two steps, let a
    // send of the other thread come between the two, and the null went out last.
    [Test]
    public async Task ANullOfTheBoxNeverReachesTheGraphWhileAnotherThreadSends()
    {
        const int sends = 3000;
        ConcurrentScheduler scheduler = new();
        CellSink<IReadOnlyList<string?>> itemsCellSink = Cell.CreateSink(List("0"));
        CellSink<string?> selectedCellSink = Cell.CreateSink<string?>("0");
        int nulls = 0;

        using IListener listener = selectedCellSink.Updates().Listen(value =>
        {
            if (value == null)
            {
                Interlocked.Increment(ref nulls);
            }
        });

        using IBindableSelection<string?> pair =
            itemsCellSink.ToSelectionImpl(selectedCellSink: selectedCellSink, scheduler: scheduler);

        SelectorBox box = new(pair);

        Thread sender = new(() =>
        {
            for (int k = 1; k <= sends; k++)
            {
                string item = k.ToString(System.Globalization.CultureInfo.InvariantCulture);

                Transaction.RunVoid(() =>
                {
                    itemsCellSink.Send(List(item));
                    selectedCellSink.Send(item);
                });
            }
        });

        sender.Start();

        while (sender.IsAlive)
        {
            scheduler.RunAll();
        }

        sender.Join();
        scheduler.RunAll();

        await Assert.That(nulls).IsEqualTo(0);
        await Assert.That(selectedCellSink.Sample()).IsEqualTo("3000");
        await Assert.That(box.Shown).IsEqualTo("3000");
    }

    /// <summary>
    ///     A normal selector. It writes null when a new list does not hold its item, and when
    ///     it gets a selection that its list does not hold.
    /// </summary>
    private sealed class SelectorBox
    {
        private readonly IReadableBindableValue<IReadOnlyList<string?>> items;
        private readonly ITwoWayBindableValue<string?> selected;
        private IReadOnlyList<string?> list;

        internal SelectorBox(IBindableSelection<string?> pair)
            : this(items: pair.Items, selected: pair.Selected)
        {
        }

        internal SelectorBox(IReadableBindableValue<IReadOnlyList<string?>> items, ITwoWayBindableValue<string?> selected)
        {
            this.items = items;
            this.selected = selected;
            this.list = items.Value;
            this.Shown = selected.Value;
            items.PropertyChanged += (_, _) => this.OnItems();
            selected.PropertyChanged += (_, _) => this.OnSelected();
        }

        internal string? Shown { get; private set; }

        private void OnItems()
        {
            this.list = this.items.Value;

            if (this.Shown == null || Holds(list: this.list, item: this.Shown))
            {
                return;
            }

            this.Shown = null;
            this.selected.Value = null;
        }

        private void OnSelected()
        {
            string? value = this.selected.Value;

            if (value == null || Holds(list: this.list, item: value))
            {
                this.Shown = value;

                return;
            }

            this.Shown = null;
            this.selected.Value = null;
        }

        private static bool Holds(IEnumerable<string?> list, string item) => list.Contains(item);
    }

    /// <summary>
    ///     A box as Avalonia's: for each new list, it writes null, and then its old item where the
    ///     new list holds it.
    /// </summary>
    private sealed class ResettingBox
    {
        private readonly IBindableSelection<string?> pair;
        private IReadOnlyList<string?> list;

        internal ResettingBox(IBindableSelection<string?> pair)
        {
            this.pair = pair;
            this.list = pair.Items.Value;
            this.Shown = pair.Selected.Value;
            pair.Items.PropertyChanged += (_, _) => this.OnItems();
            pair.Selected.PropertyChanged += (_, _) => this.OnSelected();
        }

        internal string? Shown { get; private set; }

        private void OnItems()
        {
            string? old = this.Shown;
            this.list = this.pair.Items.Value;
            this.Shown = null;
            this.pair.Selected.Value = null;

            if (old == null || !Contains(list: this.list, item: old))
            {
                return;
            }

            this.Shown = old;
            this.pair.Selected.Value = old;
        }

        private void OnSelected()
        {
            string? value = this.pair.Selected.Value;
            this.Shown = value == null || Contains(list: this.list, item: value) ? value : null;
        }

        private static bool Contains(IEnumerable<string?> list, string item) => list.Contains(item);
    }

    /// <summary>Queues work, and runs one action or all of them on demand.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class SteppingScheduler : IBindingScheduler
    {
        private readonly Queue<Action> queue = new();

        public bool CheckAccess() => true;

        public void Post(Action action) => this.queue.Enqueue(action);

        internal void RunOne() => this.queue.Dequeue()();

        internal void RunAll()
        {
            while (this.queue.Count > 0)
            {
                this.queue.Dequeue()();
            }
        }
    }

    /// <summary>
    ///     Takes posts from each thread. The test thread runs them, as the binding thread.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class ConcurrentScheduler : IBindingScheduler
    {
        private readonly ConcurrentQueue<Action> queue = new();

        public bool CheckAccess() => true;

        public void Post(Action action) => this.queue.Enqueue(action);

        internal void RunAll()
        {
            while (this.queue.TryDequeue(out Action? action))
            {
                action();
            }
        }
    }
}
