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
///     A state or an identity whose Equals compares only an id. An update gives an
///     equal state with a new credit, and each reader shows the new credit. The
///     store keeps each new instance that an edit gives.
/// </summary>
public sealed class EqualStateTests
{
    private const int FirstCredit = 10;

    private const int SecondCredit = 60;

    private const int ThirdCredit = 20;

    /// <summary>
    ///     Two updates of key 1 give it 110 and then 210. Each reader of the root, of
    ///     the keys of a view, and of a fold shows 210, if it exists before the
    ///     updates or comes after them. With a reset, each update comes in the
    ///     transaction of a new threshold of the filter and a new order of the sort.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EachReaderShowsAnUpdateToAnEqualState(bool withReset)
    {
        using Graph graph = new();

        // These readers exist before the updates.
        Cell<Maybe<Account>> oldStateCell = graph.Root.StateCell(1);
        Cell<int> oldFoldCell = graph.Root.UnorderedFold(select: static (_, account) => account.Credit, zero: 0, add: Add, subtract: Subtract);
        Cell<int> oldFilteredFoldCell = graph.Filtered.UnorderedFold(select: static (_, account) => account.Credit, zero: 0, add: Add, subtract: Subtract);
        graph.Keep(oldStateCell);
        graph.Keep(oldFoldCell, oldFilteredFoldCell);

        graph.AddCredit(withReset: withReset, credit: 100);
        graph.AddCredit(withReset: withReset, credit: 100);

        // These readers come after the updates.
        Cell<Maybe<Account>> newStateCell = graph.Root.StateCell(1);
        Cell<int> newFoldCell = graph.Root.UnorderedFold(select: static (_, account) => account.Credit, zero: 0, add: Add, subtract: Subtract);

        ReactiveCollection<int, Customer, Account> newFiltered =
            graph.Root.Filter(static (_, account) => account.Credit >= 50);

        using (Assert.Multiple())
        {
            const int total = FirstCredit + 200 + SecondCredit + ThirdCredit;
            await Assert.That(StateOf(graph: graph, key: 1).Credit).IsEqualTo(210);
            await Assert.That(CreditOf(oldStateCell)).IsEqualTo(210);
            await Assert.That(CreditOf(newStateCell)).IsEqualTo(210);
            await Assert.That(oldFoldCell.Sample()).IsEqualTo(total);
            await Assert.That(newFoldCell.Sample()).IsEqualTo(total);
            await Assert.That(oldFilteredFoldCell.Sample()).IsEqualTo(SecondCredit + FirstCredit + 200);
            await Assert.That(KeysOf(graph.Filtered)).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Any);
            await Assert.That(KeysOf(newFiltered)).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);

            // With a reset, two new orders put the order back to ascending credit.
            await Assert.That(KeysOf(graph.Sorted)).IsEquivalentTo(expected: [3, 2, 1], ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>
    ///     The per-key cells of a filter and of a sort, and the cells that a map of
    ///     the filter makes, show the two updates of key 1. With a reset, the view
    ///     compares the two sides of each change. The state of key 1 is a new
    ///     instance, thus each cell of key 1 fires.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EachCellOfAViewShowsAnUpdateToAnEqualState(bool withReset)
    {
        using Graph graph = new();
        Cell<Maybe<Account>> filteredStateCell = graph.Filtered.StateCell(1);
        Cell<Maybe<Account>> sortedStateCell = graph.Sorted.StateCell(1);
        using MappedItems<Cell<Maybe<Account>>> mappedItems = graph.Filtered.Map(project: graph.Filtered.StateCell);
        graph.Keep(filteredStateCell, sortedStateCell);
        graph.Keep(mappedItems.ItemsCell);

        graph.AddCredit(withReset: withReset, credit: 100);
        graph.AddCredit(withReset: withReset, credit: 100);

        using (Assert.Multiple())
        {
            await Assert.That(CreditOf(filteredStateCell)).IsEqualTo(210);
            await Assert.That(CreditOf(sortedStateCell)).IsEqualTo(210);

            await Assert.That(mappedItems.ItemsCell.Sample().Select(CreditOf))
                .IsEquivalentTo(expected: [SecondCredit, 210], ordering: CollectionOrdering.Any);
        }
    }

    /// <summary>
    ///     An edit removes key 1 and adds it again with an equal identity that has a
    ///     new name, and then the same for key 2. The root, a filter, and a sort show
    ///     each new name.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EachReaderShowsAnItemThatAnEqualIdentityReplaces(bool withReset)
    {
        using Graph graph = new();
        Cell<Maybe<Customer>> oldIdentityCell = graph.Root.IdentityCell(1);
        Cell<Maybe<Customer>> filteredIdentityCell = graph.Filtered.IdentityCell(2);
        Cell<Maybe<Customer>> sortedIdentityCell = graph.Sorted.IdentityCell(1);
        graph.Keep(oldIdentityCell, filteredIdentityCell, sortedIdentityCell);

        graph.Replace(withReset: withReset, item: Item(number: 1, name: "new", credit: FirstCredit));
        graph.Replace(withReset: withReset, item: Item(number: 2, name: "new", credit: SecondCredit));
        Cell<Maybe<Customer>> newIdentityCell = graph.Root.IdentityCell(1);

        using (Assert.Multiple())
        {
            await Assert.That(graph.Root.SnapshotCell.Sample().Identities[1].Name).IsEqualTo("new");
            await Assert.That(graph.Root.ShapeCell.Sample()[2].Name).IsEqualTo("new");
            await Assert.That(NameOf(oldIdentityCell)).IsEqualTo("new");
            await Assert.That(NameOf(newIdentityCell)).IsEqualTo("new");
            await Assert.That(NameOf(filteredIdentityCell)).IsEqualTo("new");
            await Assert.That(NameOf(sortedIdentityCell)).IsEqualTo("new");
        }
    }

    /// <summary>
    ///     A state that is a value type and whose Equals compares only the id. The
    ///     store keeps each value that an update gives.
    /// </summary>
    [Test]
    public async Task EachReaderShowsAnUpdateToAnEqualValueTypeState()
    {
        StreamSink<CollectionEdit<int, Customer, Balance>> editsStreamSink =
            Stream.CreateSink<CollectionEdit<int, Customer, Balance>>();

        ReactiveCollection<int, Customer, Balance> root =
            ReactiveCollection<int, Customer, Balance>.Create(
                keySelector: static customer => customer.Number,
                initialItems:
                [
                    new Item<Customer, Balance>(identity: new Customer(Number: 1, Name: "old"), state: new Balance(Id: 1, Credit: FirstCredit)),
                    new Item<Customer, Balance>(identity: new Customer(Number: 2, Name: "old"), state: new Balance(Id: 2, Credit: SecondCredit))
                ],
                editsStreamSink);

        Cell<Maybe<Balance>> oldStateCell = root.StateCell(1);
        Cell<int> oldFoldCell = root.UnorderedFold(select: static (_, balance) => balance.Credit, zero: 0, add: Add, subtract: Subtract);
        using IListener stateListener = oldStateCell.Updates().Listen(static _ => { });
        using IListener foldListener = oldFoldCell.Updates().Listen(static _ => { });

        for (int index = 0; index < 2; index++)
        {
            editsStreamSink.Send(
                CollectionEdit<int, Customer, Balance>.Update(key: 1, transform: static balance => balance with { Credit = balance.Credit + 100 }));
        }

        ReactiveCollection<int, Customer, Balance> filtered = root.Filter(static (_, balance) => balance.Credit >= 50);

        using (Assert.Multiple())
        {
            await Assert.That(root.SnapshotCell.Sample().States.TryGetState(key: 1, state: out Balance balance) ? balance.Credit : -1)
                .IsEqualTo(210);

            await Assert.That(oldStateCell.Sample().Match(onSome: static value => value.Credit, onNone: static () => -1)).IsEqualTo(210);
            await Assert.That(root.StateCell(1).Sample().Match(onSome: static value => value.Credit, onNone: static () => -1)).IsEqualTo(210);
            await Assert.That(oldFoldCell.Sample()).IsEqualTo(SecondCredit + FirstCredit + 200);
            await Assert.That(KeysOf(filtered)).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
        }
    }

    /// <summary>
    ///     An update that gives a value type with no references and the same bytes
    ///     writes nothing, thus the map of the snapshot keeps its storage. An update
    ///     to other bytes writes the value, also when Equals tells that the two values
    ///     are equal. On .NET Framework, each update of a value type writes it.
    /// </summary>
    [Test]
    public async Task AnUpdateToTheSameBytesOfAValueTypeWritesNothing()
    {
        Guid first = Guid.NewGuid();

        using (Assert.Multiple())
        {
            await AssertWrites(initial: 5, same: static value => value, other: static value => value + 1, sameWrites: !SkipsTheSameBytes);
            await AssertWrites(initial: first, same: static value => new Guid(value.ToByteArray()), other: static _ => Guid.NewGuid(), sameWrites: !SkipsTheSameBytes);

            await AssertWrites(
                initial: new Balance(Id: 1, Credit: FirstCredit),
                same: static balance => new Balance(Id: balance.Id, Credit: balance.Credit),
                other: static balance => balance with { Credit = balance.Credit + 1 },
                sameWrites: !SkipsTheSameBytes);

            // A value type that holds a reference is never equal, thus each update writes it.
            await AssertWrites(
                initial: new Labeled(Id: 1, Label: "a"),
                same: static labeled => new Labeled(Id: labeled.Id, Label: labeled.Label),
                other: static labeled => labeled with { Label = labeled.Label + "a" },
                sameWrites: true);
        }
    }

    /// <summary>
    ///     A reset in the transaction of an update of key 1 does not make a cell of
    ///     key 2 fire. The state of key 2 is the same instance on the two sides.
    /// </summary>
    [Test]
    public async Task AResetWithAnUpdateDoesNotFireACellWhoseStateIsTheSameInstance()
    {
        using Graph graph = new();
        List<int> filteredCredits = [];
        List<int> sortedCredits = [];
        using IListener filteredListener = graph.Filtered.StateCell(2).Updates().Listen(account => filteredCredits.Add(CreditOf(account)));
        using IListener sortedListener = graph.Sorted.StateCell(2).Updates().Listen(account => sortedCredits.Add(CreditOf(account)));

        graph.AddCredit(withReset: true, credit: 100);

        await Assert.That(filteredCredits).IsEmpty();
        await Assert.That(sortedCredits).IsEmpty();
    }

    /// <summary>
    ///     An update that gives the same instance changes nothing in the store. It is
    ///     a write of the key, thus a cell of a view fires, also when a reset comes
    ///     with the update.
    /// </summary>
    [Test]
    public async Task AnUpdateThatGivesTheSameInstanceChangesNoStoreAndFiresTheCell()
    {
        using Graph graph = new();
        Account before = StateOf(graph: graph, key: 2);
        List<int> filteredCredits = [];
        using IListener filteredListener = graph.Filtered.StateCell(2).Updates().Listen(account => filteredCredits.Add(CreditOf(account)));

        Transaction.RunVoid(() =>
        {
            graph.EditsStreamSink.Send(CollectionEdit<int, Customer, Account>.Update(key: 2, transform: static account => account));
            graph.ThresholdCellSink.Send(40);
        });

        await Assert.That(StateOf(graph: graph, key: 2)).IsSameReferenceAs(before);
        await Assert.That(filteredCredits).IsEquivalentTo([SecondCredit]);
    }

    /// <summary>True when this runtime can tell a value type with no references.</summary>
    private static bool SkipsTheSameBytes =>
#if NET
        true;
#else
        false;
#endif

    /// <summary>
    ///     Sends an update that gives <paramref name="same" />, and then one that
    ///     gives <paramref name="other" />. Asserts which update writes the map of the
    ///     snapshot again, and that the snapshot shows each new value.
    /// </summary>
    private static async Task AssertWrites<TState>(
        TState initial,
        Func<TState, TState> same,
        Func<TState, TState> other,
        bool sameWrites)
        where TState : notnull
    {
        StreamSink<CollectionEdit<int, Customer, TState>> editsStreamSink = Stream.CreateSink<CollectionEdit<int, Customer, TState>>();

        ReactiveCollection<int, Customer, TState> root =
            ReactiveCollection<int, Customer, TState>.Create(
                keySelector: static customer => customer.Number,
                initialItems: [new Item<Customer, TState>(identity: new Customer(Number: 1, Name: "old"), state: initial)],
                editsStreamSink);

        object storage = root.SnapshotCell.Sample().States.Pairs;
        editsStreamSink.Send(CollectionEdit<int, Customer, TState>.Update(key: 1, transform: same));
        object storageAfterSame = root.SnapshotCell.Sample().States.Pairs;

        await Assert.That(ReferenceEquals(objA: storageAfterSame, objB: storage))
            .IsEqualTo(!sameWrites)
            .Because($"an update of a {typeof(TState).Name} to the same value writes {(sameWrites ? "it" : "nothing")}");

        TState expected = other(initial);
        editsStreamSink.Send(CollectionEdit<int, Customer, TState>.Update(key: 1, transform: _ => expected));

        await Assert.That(ReferenceEquals(objA: root.SnapshotCell.Sample().States.Pairs, objB: storageAfterSame))
            .IsFalse()
            .Because($"an update of a {typeof(TState).Name} to other bytes writes it");

        await Assert.That(
                root.SnapshotCell.Sample().States.TryGetState(key: 1, state: out TState? state)
                    ? state
                    : throw new InvalidOperationException("The snapshot does not hold key 1."))
            .IsEqualTo(expected);
    }

    private static int Add(int accumulate, int value) => accumulate + value;

    private static Account StateOf(Graph graph, int key) =>
        graph.Root.SnapshotCell.Sample().States.TryGetState(key: key, state: out Account? account)
            ? account
            : throw new InvalidOperationException($"The snapshot does not hold key {key}.");

    private static int Subtract(int accumulate, int value) => accumulate - value;

    private static List<int> KeysOf<TState>(ReactiveCollection<int, Customer, TState> view) => TestUtil.Keys(view.KeysCell.Sample());

    private static int CreditOf(Cell<Maybe<Account>> stateCell) => CreditOf(stateCell.Sample());

    private static int CreditOf(Maybe<Account> account) => account.Match(onSome: static value => value.Credit, onNone: static () => -1);

    private static string NameOf(Cell<Maybe<Customer>> identityCell) =>
        identityCell.Sample().Match(onSome: static value => value.Name, onNone: static () => "none");

    private static Item<Customer, Account> Item(int number, string name, int credit) =>
        new(identity: new Customer(Number: number, Name: name), state: new Account(Id: number, Credit: credit));

    /// <summary>A customer whose Equals compares only the number.</summary>
    private sealed record Customer(int Number, string Name)
    {
        public bool Equals(Customer? other) => other is not null && other.Number == this.Number;

        public override int GetHashCode() => this.Number;
    }

    /// <summary>An account whose Equals compares only the id.</summary>
    private sealed record Account(int Id, int Credit)
    {
        public bool Equals(Account? other) => other is not null && other.Id == this.Id;

        public override int GetHashCode() => this.Id;
    }

    /// <summary>A value with a label, whose Equals compares only the id.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this test type does, and the interface's summary does not.
    private readonly record struct Labeled(int Id, string Label)
    {
        public bool Equals(Labeled other) => other.Id == this.Id;

        public override int GetHashCode() => this.Id;
    }

    /// <summary>A balance whose Equals compares only the id.</summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this test type does, and the interface's summary does not.
    private readonly record struct Balance(int Id, int Credit)
    {
        public bool Equals(Balance other) => other.Id == this.Id;

        public override int GetHashCode() => this.Id;
    }

    /// <summary>
    ///     A collection of three customers, a filter of a credit of the threshold or
    ///     more, and a sort by credit.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this graph holds, and the interface's summary does not.
    private sealed class Graph : IDisposable
    {
        private readonly List<IListener> listeners = [];

        private readonly CellSink<KeyOrder<int, Customer, Account>> orderCellSink;

        private bool isDescending;

        internal Graph()
        {
            this.EditsStreamSink = Stream.CreateSink<CollectionEdit<int, Customer, Account>>();
            this.ThresholdCellSink = Cell.CreateSink(50);
            this.orderCellSink = Cell.CreateSink(ByCredit(false));

            this.Root =
                ReactiveCollection<int, Customer, Account>.Create(
                    keySelector: static customer => customer.Number,
                    initialItems:
                    [
                        Item(number: 1, name: "old", credit: FirstCredit),
                        Item(number: 2, name: "old", credit: SecondCredit),
                        Item(number: 3, name: "old", credit: ThirdCredit)
                    ],
                    this.EditsStreamSink);

            this.Filtered =
                this.Root.Filter(
                    criteriaCell: this.ThresholdCellSink,
                    predicate: static (threshold, _, account) => account.Credit >= threshold);

            this.Sorted = this.Root.SortBy(this.orderCellSink);
            this.Keep(this.Filtered.KeysCell, this.Sorted.KeysCell);
        }

        internal StreamSink<CollectionEdit<int, Customer, Account>> EditsStreamSink { get; }

        internal CellSink<int> ThresholdCellSink { get; }

        internal ReactiveCollection<int, Customer, Account> Root { get; }

        internal ReactiveCollection<int, Customer, Account> Filtered { get; }

        internal ReactiveCollection<int, Customer, Account> Sorted { get; }

        public void Dispose()
        {
            foreach (IListener listener in this.listeners)
            {
                listener.Dispose();
            }
        }

        /// <summary>Listens to each cell, thus each one is live.</summary>
        internal void Keep<T>(params Cell<T>[] cells)
        {
            foreach (Cell<T> cell in cells)
            {
                this.listeners.Add(cell.Updates().Listen(static _ => { }));
            }
        }

        /// <summary>
        ///     Adds the credit to key 1. With a reset, the threshold and the order also
        ///     change in that transaction.
        /// </summary>
        internal void AddCredit(bool withReset, int credit) =>
            this.InTransaction(
                withReset: withReset,
                edit: CollectionEdit<int, Customer, Account>.Update(key: 1, transform: account => account with { Credit = account.Credit + credit }));

        /// <summary>Removes the key of the item and adds the item in one edit.</summary>
        internal void Replace(bool withReset, Item<Customer, Account> item) =>
            this.InTransaction(
                withReset: withReset,
                edit: CollectionEdit<int, Customer, Account>.Remove(item.Identity.Number)
                    .CombineWith(CollectionEdit<int, Customer, Account>.Add(item)));

        private static KeyOrder<int, Customer, Account> ByCredit(bool isDescending) =>
            KeyOrder<int, Customer, Account>.By(
                selector: static (_, account) => account.Credit,
                sortComparer: Comparer<int>.Default,
                isDescending: isDescending);

        private void InTransaction(bool withReset, CollectionEdit<int, Customer, Account> edit) =>
            Transaction.RunVoid(() =>
            {
                this.EditsStreamSink.Send(edit);

                if (!withReset)
                {
                    return;
                }

                this.isDescending = !this.isDescending;
                this.orderCellSink.Send(ByCredit(this.isDescending));
                this.ThresholdCellSink.Send(this.ThresholdCellSink.Sample() == 50 ? 40 : 50);
            });
    }
}
