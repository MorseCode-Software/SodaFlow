using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     A state or an identity that is a value type, in the per-key cells of a view.
///     A key shifts in a window, or a reset comes with an edit. On .NET 6 and later,
///     a part with new bytes then reaches each cell, also when its Equals tells that
///     it is equal. On .NET Framework, the cell asks Equals and keeps the old value.
///     A part that does not change makes no cell fire.
/// </summary>
public sealed class ValueTypePartTests
{
    /// <summary>True when a cell of a view compares a value type by its bytes.</summary>
    private static bool ComparesBytes =>
#if NET
        true;
#else
        false;
#endif

    /// <summary>
    ///     Key 1 arrives before key 2 in the page, and an update of key 2 gives a
    ///     balance that is equal by its id. Key 2 shifts in the page. Each cell of
    ///     key 2 shows the new credit, and the old credit on .NET Framework.
    /// </summary>
    [Test]
    public async Task ACellOfAKeyThatShiftsInAWindowShowsAnEqualValueTypeState()
    {
        using Page<Balance> page = new(state: static number => new Balance(Id: number, Credit: number));
        Cell<Maybe<Balance>> stateCell = page.Keep(page.Window.StateCell(2));
        Cell<Maybe<Item<Tag, Balance>>> itemCell = page.Keep(page.Window.ItemCell(2));

        page.AddFirstAndUpdate(transform: static balance => balance with { Credit = 100 });

        int expected = ComparesBytes ? 100 : 2;

        using (Assert.Multiple())
        {
            await Assert.That(stateCell.Sample().Match(onSome: static balance => balance.Credit, onNone: static () => -1)).IsEqualTo(expected);
            await Assert.That(itemCell.Sample().Match(onSome: static item => item.State.Credit, onNone: static () => -1)).IsEqualTo(expected);

            await Assert.That(page.Window.StateCell(2).Sample().Match(onSome: static balance => balance.Credit, onNone: static () => -1))
                .IsEqualTo(expected);
        }
    }

    /// <summary>
    ///     A decimal of 1.50 is equal to 1.5, and its bytes differ. Key 2 shifts in
    ///     the page, and its cell shows 1.50, and 1.5 on .NET Framework.
    /// </summary>
    [Test]
    public async Task ACellOfAKeyThatShiftsInAWindowShowsTheScaleOfADecimal()
    {
        using Page<decimal> page = new(state: static _ => 1.5m);
        Cell<Maybe<decimal>> stateCell = page.Keep(page.Window.StateCell(2));

        page.AddFirstAndUpdate(transform: static _ => 1.50m);

        await Assert.That(stateCell.Sample().Match(onSome: static value => value.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), onNone: static () => "none"))
            .IsEqualTo(ComparesBytes ? "1.50" : "1.5");
    }

    /// <summary>
    ///     An update of key 2 comes in the transaction of a new threshold of a filter.
    ///     The key stays in the filter, and its cell shows the new credit, and the
    ///     old credit on .NET Framework.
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
            .IsEqualTo(ComparesBytes ? 200 : 20);
    }

    /// <summary>
    ///     An add replaces key 2 with an identity that is equal by its number, and a
    ///     new version. Key 2 shifts in the page, and each cell of key 2 shows the
    ///     new version, and the old version on .NET Framework.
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

        int expected = ComparesBytes ? 1 : 0;

        using (Assert.Multiple())
        {
            await Assert.That(identityCell.Sample().Match(onSome: static tag => tag.Version, onNone: static () => -1)).IsEqualTo(expected);
            await Assert.That(itemCell.Sample().Match(onSome: static item => item.Identity.Version, onNone: static () => -1)).IsEqualTo(expected);
        }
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
