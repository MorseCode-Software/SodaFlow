using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     A state or an identity that is a value type, in the per-key cells of a view.
///     A key shifts in a window, or a reset comes with an edit. A part that the edit
///     wrote then reaches each cell, also when its Equals tells that it is equal. A
///     key that the edit did not write makes no cell fire.
/// </summary>
public sealed class ValueTypePartTests
{
    /// <summary>
    ///     Key 1 arrives before key 2 in the page, and an update of key 2 gives a
    ///     balance that is equal by its id. Key 2 shifts in the page. Each cell of
    ///     key 2 shows the new credit.
    /// </summary>
    [Test]
    public async Task ACellOfAKeyThatShiftsInAWindowShowsAnEqualValueTypeState()
    {
        using Page<Balance> page = new(state: static number => new Balance(Id: number, Credit: number));
        Cell<Maybe<Balance>> stateCell = page.Keep(page.Window.StateCell(2));
        Cell<Maybe<Item<Tag, Balance>>> itemCell = page.Keep(page.Window.ItemCell(2));

        page.AddFirstAndUpdate(transform: static balance => balance with { Credit = 100 });

        using (Assert.Multiple())
        {
            await Assert.That(stateCell.Sample().Match(onSome: static balance => balance.Credit, onNone: static () => -1)).IsEqualTo(100);
            await Assert.That(itemCell.Sample().Match(onSome: static item => item.State.Credit, onNone: static () => -1)).IsEqualTo(100);

            await Assert.That(page.Window.StateCell(2).Sample().Match(onSome: static balance => balance.Credit, onNone: static () => -1))
                .IsEqualTo(100);
        }
    }

    /// <summary>
    ///     The state holds a string, and it is equal by its id. Key 1 arrives before
    ///     key 2 in the page in the edit that gives key 2 a new name, and a second
    ///     edit removes key 1. Each edit shifts key 2. The cell shows the new name,
    ///     and it fires only for the edit that wrote the state.
    /// </summary>
    [Test]
    public async Task ACellOfAKeyThatShiftsShowsAnEqualStateThatHoldsAReference()
    {
        using Page<Named> page = new(state: static number => new Named(Id: number, Name: "old"));
        Cell<Maybe<Named>> stateCell = page.Keep(page.Window.StateCell(2));
        int firings = 0;
        using IListener otherListener = page.Window.StateCell(2).Updates().Listen(_ => firings++);

        page.AddFirstAndUpdate(transform: static named => named with { Name = "new" });
        page.Send(CollectionEdit<int, Tag, Named>.Remove(1));

        using (Assert.Multiple())
        {
            await Assert.That(stateCell.Sample().Match(onSome: static named => named.Name, onNone: static () => "none")).IsEqualTo("new");
            await Assert.That(firings).IsEqualTo(1);
        }
    }

    /// <summary>
    ///     The state holds a string, and it is equal by its id. An update of key 2
    ///     comes in the transaction of a new limit, and key 3 gets no edit. The cell of
    ///     key 2 shows the new name, and the cell of key 3 does not fire. With a new
    ///     order above the window in the same transaction, the window reports a
    ///     reset. With the new limit alone, it reports an insert and an update.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ACellOfAWindowShowsAnEqualStateThatHoldsAReferenceAtAReset(bool withReset)
    {
        StreamSink<CollectionEdit<int, Tag, Named>> editsStreamSink = Stream.CreateSink<CollectionEdit<int, Tag, Named>>();
        CellSink<int> limitCellSink = Cell.CreateSink(3);

        ReactiveCollection<int, Tag, Named> root =
            ReactiveCollection<int, Tag, Named>.Create(
                keySelector: static tag => tag.Number,
                initialItems: Enumerable.Range(start: 1, count: 4).Select(static number => ItemOf(number: number, state: new Named(Id: number, Name: "old"))),
                editsStreamSink);

        // The two orders give the same sequence. A change of the order builds the window again.
        CellSink<KeyOrder<int, Tag, Named>> orderCellSink = Cell.CreateSink(KeyOrder<int, Tag, Named>.ByKey());
        ReactiveCollection<int, Tag, Named> window = root.SortBy(orderCellSink).Take(limitCellSink);
        Cell<Maybe<Named>> stateCell = window.StateCell(2);
        int otherFirings = 0;
        List<bool> resets = [];
        using IListener resetListener = window.KeyChangesStream.Listen(change => resets.Add(change.IsReset));
        using IListener stateListener = stateCell.Updates().Listen(static _ => { });
        using IListener otherListener = window.StateCell(3).Updates().Listen(_ => otherFirings++);

        Transaction.RunVoid(() =>
        {
            editsStreamSink.Send(CollectionEdit<int, Tag, Named>.Update(key: 2, transform: static named => named with { Name = "new" }));
            limitCellSink.Send(4);

            if (withReset)
            {
                orderCellSink.Send(KeyOrder<int, Tag, Named>.By(static (tag, _) => tag.Number));
            }
        });

        using (Assert.Multiple())
        {
            await Assert.That(resets).IsEquivalentTo(expected: [withReset], ordering: CollectionOrdering.Matching);
            await Assert.That(window.KeysCell.Sample().Count).IsEqualTo(4);
            await Assert.That(stateCell.Sample().Match(onSome: static named => named.Name, onNone: static () => "none")).IsEqualTo("new");
            await Assert.That(otherFirings).IsEqualTo(0);
        }
    }

    /// <summary>
    ///     A decimal of 1.50 is equal to 1.5, and its bytes differ. Key 2 shifts in
    ///     the page, and its cell shows 1.50.
    /// </summary>
    [Test]
    public async Task ACellOfAKeyThatShiftsInAWindowShowsTheScaleOfADecimal()
    {
        using Page<decimal> page = new(state: static _ => 1.5m);
        Cell<Maybe<decimal>> stateCell = page.Keep(page.Window.StateCell(2));

        page.AddFirstAndUpdate(transform: static _ => 1.50m);

        await Assert.That(stateCell.Sample().Match(onSome: static value => value.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), onNone: static () => "none"))
            .IsEqualTo("1.50");
    }

    /// <summary>
    ///     An update of key 2 comes in the transaction of a new threshold of a filter.
    ///     The key stays in the filter, and its cell shows the new credit.
    /// </summary>
    [Test]
    public async Task ACellOfAFilterShowsAnEqualValueTypeStateAtAReset()
    {
        StreamSink<CollectionEdit<int, Tag, Balance>> editsStreamSink = Stream.CreateSink<CollectionEdit<int, Tag, Balance>>();
        CellSink<int> thresholdCellSink = Cell.CreateSink(0);

        ReactiveCollection<int, Tag, Balance> root =
            ReactiveCollection<int, Tag, Balance>.Create(
                keySelector: static tag => tag.Number,
                initialItems: [ItemOf(number: 1, state: new Balance(Id: 1, Credit: 10)), ItemOf(number: 2, state: new Balance(Id: 2, Credit: 20))],
                editsStreamSink);

        ReactiveCollection<int, Tag, Balance> filtered =
            root.Filter(criteriaCell: thresholdCellSink, predicate: static (threshold, _, balance) => balance.Credit >= threshold);

        Cell<Maybe<Balance>> stateCell = filtered.StateCell(2);
        using IListener keysListener = filtered.KeysCell.Updates().Listen(static _ => { });
        using IListener stateListener = stateCell.Updates().Listen(static _ => { });

        Transaction.RunVoid(() =>
        {
            editsStreamSink.Send(CollectionEdit<int, Tag, Balance>.Update(key: 2, transform: static balance => balance with { Credit = 200 }));
            thresholdCellSink.Send(15);
        });

        await Assert.That(stateCell.Sample().Match(onSome: static balance => balance.Credit, onNone: static () => -1))
            .IsEqualTo(200);
    }

    /// <summary>
    ///     An add replaces key 2 with an identity that is equal by its number, and a
    ///     new version. Key 2 shifts in the page, and each cell of key 2 shows the
    ///     new version.
    /// </summary>
    [Test]
    public async Task ACellOfAKeyThatShiftsInAWindowShowsAnEqualValueTypeIdentity()
    {
        using Page<int> page = new(state: static number => number);
        Cell<Maybe<Tag>> identityCell = page.Keep(page.Window.IdentityCell(2));
        Cell<Maybe<Item<Tag, int>>> itemCell = page.Keep(page.Window.ItemCell(2));

        page.Send(
            CollectionEdit<int, Tag, int>.Add(ItemOf(number: 1, state: 1))
                .CombineWith(CollectionEdit<int, Tag, int>.Remove(2))
                .CombineWith(CollectionEdit<int, Tag, int>.Add(new Item<Tag, int>(identity: new Tag(Number: 2, Version: 1), state: 2))));

        using (Assert.Multiple())
        {
            await Assert.That(identityCell.Sample().Match(onSome: static tag => tag.Version, onNone: static () => -1)).IsEqualTo(1);
            await Assert.That(itemCell.Sample().Match(onSome: static item => item.Identity.Version, onNone: static () => -1)).IsEqualTo(1);
        }
    }

    /// <summary>
    ///     The identity holds a string. An edit adds key 1 before key 2 in the page
    ///     and updates the state of key 2. Only an add writes an identity, thus the
    ///     cell of the identity of key 2 does not fire.
    /// </summary>
    [Test]
    public async Task ACellOfAnIdentityThatHoldsAReferenceDoesNotFireAtAStateUpdateOfAKeyThatShifts()
    {
        StreamSink<CollectionEdit<int, Named, int>> editsStreamSink = Stream.CreateSink<CollectionEdit<int, Named, int>>();

        ReactiveCollection<int, Named, int> root =
            ReactiveCollection<int, Named, int>.Create(
                keySelector: static named => named.Id,
                initialItems: [NamedItemOf(2), NamedItemOf(3)],
                editsStreamSink);

        ReactiveCollection<int, Named, int> window = root.SortByKey().Take(2);
        Cell<Maybe<int>> stateCell = window.StateCell(2);
        int identityFirings = 0;
        using IListener stateListener = stateCell.Updates().Listen(static _ => { });
        using IListener identityListener = window.IdentityCell(2).Updates().Listen(_ => identityFirings++);

        editsStreamSink.Send(
            CollectionEdit<int, Named, int>.Add(NamedItemOf(1))
                .CombineWith(CollectionEdit<int, Named, int>.Update(key: 2, transform: static _ => 20)));

        using (Assert.Multiple())
        {
            await Assert.That(stateCell.Sample().Match(onSome: static state => state, onNone: static () => -1)).IsEqualTo(20);
            await Assert.That(identityFirings).IsEqualTo(0);
        }

        return;

        static Item<Named, int> NamedItemOf(int number) => new(identity: new Named(Id: number, Name: "name"), state: number);
    }

    /// <summary>
    ///     Key 1 arrives before key 2 in the page, and no edit touches key 2. Key 2
    ///     shifts in the page, and no cell of key 2 fires.
    /// </summary>
    [Test]
    public async Task ACellOfAKeyThatOnlyShiftsInAWindowDoesNotFire()
    {
        using Page<Balance> page = new(state: static number => new Balance(Id: number, Credit: number));
        int firings = 0;
        using IListener stateListener = page.Window.StateCell(2).Updates().Listen(_ => firings++);
        using IListener identityListener = page.Window.IdentityCell(2).Updates().Listen(_ => firings++);
        using IListener itemListener = page.Window.ItemCell(2).Updates().Listen(_ => firings++);

        page.Send(CollectionEdit<int, Tag, Balance>.Add(ItemOf(number: 1, state: new Balance(Id: 1, Credit: 1))));

        using (Assert.Multiple())
        {
            await Assert.That(page.Window.KeysCell.Sample().Count).IsEqualTo(2);
            await Assert.That(firings).IsEqualTo(0);
        }
    }

    private static Item<Tag, TState> ItemOf<TState>(int number, TState state) => new(identity: new Tag(Number: number, Version: 0), state: state);

    /// <summary>An identity whose Equals compares only the number.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this test type does, and the interface's summary does not.
    private readonly record struct Tag(int Number, int Version)
    {
        public bool Equals(Tag other) => other.Number == this.Number;

        public override int GetHashCode() => this.Number;
    }

    /// <summary>A balance whose Equals compares only the id.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this test type does, and the interface's summary does not.
    private readonly record struct Balance(int Id, int Credit)
    {
        public bool Equals(Balance other) => other.Id == this.Id;

        public override int GetHashCode() => this.Id;
    }

    /// <summary>A value that holds a reference, and whose Equals compares only the id.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this test type does, and the interface's summary does not.
    private readonly record struct Named(int Id, string Name)
    {
        public bool Equals(Named other) => other.Id == this.Id;

        public override int GetHashCode() => this.Id;
    }

    /// <summary>Keys 2 and 3, sorted by key, and a page of the first two keys.</summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this graph holds, and the interface's summary does not.
    private sealed class Page<TState> : IDisposable
    {
        private readonly StreamSink<CollectionEdit<int, Tag, TState>> editsStreamSink;

        private readonly List<IListener> listeners = [];

        private readonly Func<int, TState> state;

        internal Page(Func<int, TState> state)
        {
            this.state = state;
            this.editsStreamSink = Stream.CreateSink<CollectionEdit<int, Tag, TState>>();

            ReactiveCollection<int, Tag, TState> root =
                ReactiveCollection<int, Tag, TState>.Create(
                    keySelector: static tag => tag.Number,
                    initialItems: [ItemOf(number: 2, state: state(2)), ItemOf(number: 3, state: state(3))],
                    this.editsStreamSink);

            this.Window = root.SortByKey().Take(2);
            this.Keep(this.Window.KeysCell);
        }

        internal ReactiveCollection<int, Tag, TState> Window { get; }

        public void Dispose()
        {
            foreach (IListener listener in this.listeners)
            {
                listener.Dispose();
            }
        }

        /// <summary>Listens to the cell, thus it is live.</summary>
        internal Cell<T> Keep<T>(Cell<T> cell)
        {
            this.listeners.Add(cell.Updates().Listen(static _ => { }));

            return cell;
        }

        internal void Send(CollectionEdit<int, Tag, TState> edit) => this.editsStreamSink.Send(edit);

        /// <summary>Adds key 1, and updates key 2, in one edit.</summary>
        internal void AddFirstAndUpdate(Func<TState, TState> transform) =>
            this.Send(
                CollectionEdit<int, Tag, TState>.Add(ItemOf(number: 1, state: this.state(1)))
                    .CombineWith(CollectionEdit<int, Tag, TState>.Update(key: 2, transform: transform)));
    }
}
