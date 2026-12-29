using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     How a language package shows a selection in the graph: a <c>Maybe</c> in C#,
///     an option in F#. The core package knows neither type.
/// </summary>
/// <typeparam name="T">The type of an item.</typeparam>
/// <typeparam name="TOption">The type of a selection in the graph.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class SelectionOptionKind<T, TOption>
{
    private readonly Func<T, TOption> some;
    private readonly Func<TOption, (bool HasValue, T Value)> read;

    internal SelectionOptionKind(TOption none, Func<T, TOption> some, Func<TOption, (bool HasValue, T Value)> read)
    {
        this.None = none;
        this.some = some;
        this.read = read;
    }

    /// <summary>No selection.</summary>
    internal TOption None { get; }

    internal TOption Some(T value) => this.some(value);

    internal bool TryGetValue(TOption option, out T value)
    {
        (bool hasValue, T item) = this.read(option);
        value = item;

        return hasValue;
    }
}

/// <summary>The pair of a list and its selection, as the core package builds it for a language package.</summary>
/// <typeparam name="T">The type of an item.</typeparam>
/// <typeparam name="TOption">The type of a selection in the graph.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal interface ISelectionCore<T, TOption> : IBindable
{
    /// <summary>The list, for the items of the control.</summary>
    IOneWayBindableValue<IReadOnlyList<T>> Items { get; }

    /// <summary>The selection, for the selected item of a control: null, or an item.</summary>
    ITwoWayBindableValue<object?> Selected { get; }

    /// <summary>The selection in the type of the graph. Its cell is the valid selection.</summary>
    ITwoWayBindableValue<TOption> SelectedOption { get; }
}

internal static partial class BindableCoreExtensionMethods
{
    /// <summary>
    ///     Shows a list cell and a selection cell as a list and its selection, as one
    ///     pair. The view writes the selection with <paramref name="write" />.
    /// </summary>
    /// <param name="itemsCell">The list.</param>
    /// <param name="selectedCell">The selection that the application gives.</param>
    /// <param name="write">Sends a selection: each write of the view, and each correction of the pair.</param>
    /// <param name="kind">The option type of the language package.</param>
    /// <param name="scheduler">Moves notifications to the binding thread.</param>
    /// <param name="comparer">Compares two items. Null selects the default comparer.</param>
    /// <param name="handleWriteFailure">Gets each write that the graph threw on.</param>
    /// <param name="chooseSelection">
    ///     Null for a selection that can be empty. Otherwise, it gives the item to select
    ///     where the selection is not valid and the list is not empty. It gets the new
    ///     list, the list before, the lost selection, and its index in the list before.
    /// </param>
    internal static ISelectionCore<T, TOption> ToSelectionImpl<T, TOption>(
        this Cell<IReadOnlyList<T>> itemsCell,
        Cell<TOption> selectedCell,
        Action<TOption> write,
        SelectionOptionKind<T, TOption> kind,
        IBindingScheduler scheduler,
        IEqualityComparer<T>? comparer = null,
        Action<BindableWriteFailure>? handleWriteFailure = null,
        Func<IReadOnlyList<T>, IReadOnlyList<T>, TOption, int, T>? chooseSelection = null)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectedCell, paramName: nameof(selectedCell));
        ThrowHelper.ThrowIfNull(argument: write, paramName: nameof(write));
        ThrowHelper.ThrowIfNull(argument: kind, paramName: nameof(kind));
        ThrowHelper.ThrowIfNull(argument: scheduler, paramName: nameof(scheduler));

        return new BindableSelection<T, TOption>(
            itemsCell: itemsCell,
            givenCell: selectedCell,
            write: write,
            kind: kind,
            scheduler: scheduler,
            comparer: comparer ?? EqualityComparer<T>.Default,
            handleWriteFailure: handleWriteFailure,
            chooseSelection: chooseSelection);
    }

    /// <summary>A list and its selection, as one pair.</summary>
    /// <remarks>
    ///     <para>
    ///         The graph never holds a selection that is not in the list. The pair keeps
    ///         a state cell of the list and the valid selection. A change of the list or
    ///         of the given selection makes a new state: the given selection where the
    ///         list holds it, as the object of the list. Otherwise, the item of the
    ///         callback where the list is not empty, or no selection. Where the state
    ///         differs from the given selection, the pair sends the state to the given
    ///         sink in a posted action. A posted action runs in a child transaction
    ///         before the lock is free. Thus, no other thread sees the given sink with a
    ///         selection that is not valid.
    ///     </para>
    ///     <para>
    ///         The pair shows the list and the selection through views of its own. Thus,
    ///         it knows when each raise starts and ends. The two views of the selection
    ///         show one selection, and a write of either one goes through one rule.
    ///     </para>
    ///     <para>
    ///         With no callback, a write stays out of the graph only where all of these
    ///         hold. The list raises now. The write is no selection, or the selection
    ///         that the pair showed when the outermost raise of the list started
    ///         ("before"). The graph's selection is an item and is not "before". The last
    ///         test reads the graph in the transaction of the write. Thus, a send of
    ///         another thread cannot come between the test and the send. With a
    ///         callback, each write during a raise of the list stays out. A control that
    ///         selects an item of its own for a new list then stays with the graph.
    ///     </para>
    ///     <para>
    ///         A raise of the selection waits while the list raises, and while a list
    ///         comes that the screen does not have yet. During the delay, the selection
    ///         gives what the pair showed before. The end of the raise of the list gives
    ///         the selection, unless a refresh of the selection waits. Only the binding
    ///         thread touches the fields that are not read-only, except
    ///         <see cref="disposed" />.
    ///     </para>
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class BindableSelection<T, TOption> : ISelectionCore<T, TOption>
    {
        /// <summary>This is cached, thus each notification makes no allocation.</summary>
        // ReSharper disable once StaticMemberInGenericType - Each T gets one instance. It is read-only, thus that is safe.
        private static readonly PropertyChangedEventArgs ValueChangedEventArgs = new("Value");

        private readonly OneWayBindableValue<IReadOnlyList<T>> items;

        private readonly TwoWayBindableValue<TOption> selected;

        /// <summary>
        ///     The state of the list and the valid selection. The construction transaction
        ///     sets it, before a posted correction of the first state can read it.
        /// </summary>
        private Cell<SelectionState> stateCell;

        /// <summary>
        ///     The listener that corrects the given sink. The subscription is weak, thus
        ///     this field keeps it alive.
        /// </summary>
        private readonly IListener correction;

        private readonly Action<TOption> write;

        private readonly SelectionOptionKind<T, TOption> kind;

        private readonly IEqualityComparer<T> comparer;

        private readonly Func<IReadOnlyList<T>, IReadOnlyList<T>, TOption, int, T>? chooseSelection;

        private readonly ItemsView itemsView;

        private readonly OptionView optionView;

        private readonly ObjectView objectView;

        private int disposed;

        /// <summary>The depth of the raises of the list. Zero outside them.</summary>
        private int itemsRaises;

        /// <summary>What the pair showed as the selection when the outermost raise of the list started.</summary>
        private TOption before;

        /// <summary>
        ///     True from the start of the outermost raise of the list until a write of that
        ///     raise goes to the graph. After such a write, the control's old item is not
        ///     an answer to the new list, thus <see cref="before" /> keeps no write out.
        /// </summary>
        private bool beforeApplies;

        /// <summary>
        ///     The list of the last raise of the list that ended. Null until that first
        ///     raise ends. Then the initial list is on the screen.
        /// </summary>
        private IReadOnlyList<T>? screenList;

        /// <summary>True while a raise of the selection waits for the raise of its list.</summary>
        private bool selectedWaits;

        /// <summary>The last selection that the control got or wrote. See <see cref="hasShown" />.</summary>
        private TOption shown;

        /// <summary>True after the control got or wrote a selection.</summary>
        private bool hasShown;

        /// <summary>The depth of the raises of the selection. Zero outside them.</summary>
        private int selectedRaises;

        /// <summary>The selection that the current raise of the selection gives.</summary>
        private TOption raisedSelection;

        /// <summary>
        ///     True after a write in a raise of the selection, until the next notification
        ///     of the two-way value. Where the graph then gives <see cref="echoSelection" />
        ///     again, the pair does not raise. See <see cref="OnSelectedChanged" />.
        /// </summary>
        private bool echoWaits;

        /// <summary>The selection that the raise of a write in a raise gave. See <see cref="echoWaits" />.</summary>
        private TOption echoSelection;

        /// <summary>
        ///     True only while the setter of the selection runs a write that can stay
        ///     out. A write that waits for an open transaction runs after the setter.
        ///     Then this is false, and the write goes to the graph.
        /// </summary>
        private bool writeCanStayOut;

        internal BindableSelection(
            Cell<IReadOnlyList<T>> itemsCell,
            Cell<TOption> givenCell,
            Action<TOption> write,
            SelectionOptionKind<T, TOption> kind,
            IBindingScheduler scheduler,
            IEqualityComparer<T> comparer,
            Action<BindableWriteFailure>? handleWriteFailure,
            Func<IReadOnlyList<T>, IReadOnlyList<T>, TOption, int, T>? chooseSelection)
        {
            this.write = write;
            this.kind = kind;
            this.comparer = comparer;
            this.chooseSelection = chooseSelection;
            this.before = kind.None;
            this.shown = kind.None;
            this.raisedSelection = kind.None;
            this.echoSelection = kind.None;

            // The first state is a lazy sample, which the transaction forces at its close, as the first
            // value of a bindable. Thus, a pair can be built in a loop block before the loop closes, and
            // the callback never runs in the call. The listener comes from the same transaction.
            // ReSharper disable once NullableWarningSuppressionIsUsed - The transaction below sets it.
            this.stateCell = null!;

            this.correction = TransactionInternal.RunImpl(() =>
            {
                Cell<(IReadOnlyList<T> List, TOption Given)> inputsCell =
                    itemsCell.LiftImpl(secondCell: givenCell, f: static (list, given) => (list, given));

                Cell<SelectionState> state = inputsCell.UpdatesImpl.AccumLazyImpl(
                    initialState: new LazySample<SelectionState>(_ => this.DecideFirst(inputsCell.SampleImpl())),
                    f: (inputs, previous) => this.Decide(list: inputs.List, given: inputs.Given, previous: previous));

                this.stateCell = state;

                return state.UpdatesImpl.ListenImpl(this.PostCorrection);
            });

            this.items = new OneWayBindableValue<IReadOnlyList<T>>(
                cell: itemsCell,
                scheduler: scheduler,
                comparer: SameList.Instance);

            try
            {
                this.selected = new TwoWayBindableValue<TOption>(
                    cell: this.stateCell.MapImpl(static state => state.Selection).CalmImpl(this.IsTheSameSelection),
                    write: this.WriteFromView,
                    scheduler: scheduler,
                    comparer: new OptionComparer(this),
                    handleWriteFailure: handleWriteFailure);
            }
            catch
            {
                // The pair does not exist for the caller. Thus, it disposes what it made here.
                this.items.Dispose();
                this.correction.Dispose();

                throw;
            }

            this.itemsView = new ItemsView(this);
            this.optionView = new OptionView(this);
            this.objectView = new ObjectView(pair: this, cell: this.selected.Cell.MapImpl(this.ToObject));
            this.items.PropertyChanged += this.OnItemsChanged;
            this.selected.PropertyChanged += this.OnSelectedChanged;
        }

        /// <inheritdoc />
        public IOneWayBindableValue<IReadOnlyList<T>> Items => this.itemsView;

        /// <inheritdoc />
        public ITwoWayBindableValue<object?> Selected => this.objectView;

        /// <inheritdoc />
        public ITwoWayBindableValue<TOption> SelectedOption => this.optionView;

        private bool IsDisposed => Volatile.Read(ref this.disposed) != 0;

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(location1: ref this.disposed, value: 1) != 0)
            {
                return;
            }

            // A delay ends with no raise.
            this.selectedWaits = false;
            this.correction.Dispose();
            this.selected.Dispose();
            this.items.Dispose();
            this.itemsView.ClearHandlers();
            this.optionView.ClearHandlers();
            this.objectView.ClearHandlers();
        }

        private static bool IsSame(T found, T given) =>
            typeof(T).IsValueType || ReferenceEquals(objA: found, objB: given);

        /// <summary>The first state, with no list before it. It posts its own correction.</summary>
        private SelectionState DecideFirst((IReadOnlyList<T> List, TOption Given) inputs)
        {
            SelectionState first = this.Decide(
                list: inputs.List,
                given: inputs.Given,
                previous: new SelectionState(list: inputs.List, selection: this.kind.None, correction: false));

            this.PostCorrection(first);

            return first;
        }

        /// <summary>
        ///     Gives the valid state for a list and a given selection. It runs in the
        ///     transaction of the change, and <paramref name="previous" /> is the state
        ///     before that transaction.
        /// </summary>
        private SelectionState Decide(IReadOnlyList<T> list, TOption given, SelectionState previous)
        {
            TOption lost = this.kind.None;
            int lostIndex = -1;
            bool givenHasItem = this.kind.TryGetValue(option: given, value: out T givenItem);

            if (givenHasItem)
            {
                if (this.TryFind(list: list, item: givenItem, found: out T found))
                {
                    // The object of the list, also where an equal object was given.
                    return new SelectionState(
                        list: list,
                        selection: this.kind.Some(found),
                        correction: !IsSame(found: found, given: givenItem));
                }

                lost = given;
                lostIndex = this.IndexOf(list: previous.List, item: givenItem);
            }

            if (this.chooseSelection == null || list.Count == 0)
            {
                // Only a given item that is not valid needs a correction to no selection.
                return new SelectionState(list: list, selection: this.kind.None, correction: givenHasItem);
            }

            T chosen = this.chooseSelection(arg1: list, arg2: previous.List, arg3: lost, arg4: lostIndex);

            if (!this.TryFind(list: list, item: chosen, found: out T chosenFound))
            {
                throw new InvalidOperationException(
                    $"The callback of the selection gave {chosen}, and the list does not hold it. The callback must give "
                    + "an item of the list that it gets.");
            }

            return new SelectionState(list: list, selection: this.kind.Some(chosenFound), correction: true);
        }

        /// <summary>
        ///     Sends the valid selection to the given sink where it differs from the given
        ///     selection. The post runs in a child transaction, before the lock is free.
        /// </summary>
        /// <remarks>
        ///     The post reads the state again, in its own transaction, and sends only where
        ///     that state still needs the correction. Another action that the application
        ///     posts in the same root can run first and send a valid selection. A send of
        ///     the old correction then wrote over it.
        /// </remarks>
        private void PostCorrection(SelectionState state)
        {
            if (!state.Correction)
            {
                return;
            }

            TransactionInternal.PostImpl(this.CorrectNow);
        }

        private void CorrectNow()
        {
            SelectionState state = this.stateCell.SampleImpl();

            if (state.Correction)
            {
                this.write(state.Selection);
            }
        }

        private object? ToObject(TOption option) => this.kind.TryGetValue(option: option, value: out T value) ? value : null;

        private TOption FromObject(object? value) => value is T item ? this.kind.Some(item) : this.kind.None;

        private void OnItemsChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (this.IsDisposed)
            {
                return;
            }

            bool outermost = this.itemsRaises == 0;

            if (outermost)
            {
                this.before = this.selectedWaits ? this.shown : this.selected.Value;
                this.beforeApplies = true;
            }

            this.itemsRaises++;

            try
            {
                this.itemsView.Raise();
            }
            finally
            {
                this.itemsRaises--;

                if (outermost)
                {
                    this.EndOfTheRaiseOfTheList();
                }
            }
        }

        private void EndOfTheRaiseOfTheList()
        {
            if (this.IsDisposed)
            {
                return;
            }

            this.screenList = this.items.Value;
            this.beforeApplies = false;

            if (!this.selectedWaits)
            {
                return;
            }

            // The last raise of the selection always gives the value of the graph. Where a refresh of
            // the selection waits, the two-way value can hold a write of the control that stayed out,
            // thus the pair reads the graph, and shows that value until the refresh runs. The refresh
            // can find no change and raise nothing.
            //
            // A list that comes after this one keeps the wait, as for each raise of the selection. The
            // end of its raise gives the selection.
            if (this.selected.RefreshWaits)
            {
                TOption graphSelection = this.stateCell.SampleImpl().Selection;

                if (this.AListIsComing(graphSelection))
                {
                    return;
                }

                this.RaiseViews(graphSelection);

                return;
            }

            if (this.AListIsComing(this.selected.Value))
            {
                return;
            }

            this.selectedWaits = false;
            this.RaiseSelected();
        }

        private void OnSelectedChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (this.IsDisposed)
            {
                return;
            }

            // A handler of the selection, or a control that cannot show it, refused the selection of a
            // raise with a write. Where the graph gives that selection again, as a callback does, a new
            // raise brings the same refusal, with no end. The control got that selection in the raise.
            if (this.echoWaits)
            {
                this.echoWaits = false;

                if (this.IsTheSameSelection(x: this.selected.Value, y: this.echoSelection))
                {
                    return;
                }
            }

            if (this.hasShown && (this.itemsRaises > 0 || this.AListIsComing(this.selected.Value)))
            {
                this.selectedWaits = true;

                return;
            }

            this.selectedWaits = false;
            this.RaiseSelected();
        }

        private void RaiseSelected() => this.RaiseViews(this.selected.Value);

        /// <summary>Raises the two views of the selection, with the selection that they then give.</summary>
        private void RaiseViews(TOption selection)
        {
            this.shown = selection;
            this.hasShown = true;
            this.raisedSelection = selection;
            this.selectedRaises++;

            try
            {
                this.optionView.Raise();
                this.objectView.Raise();
            }
            finally
            {
                this.selectedRaises--;
            }
        }

        /// <summary>
        ///     True where the list on the screen does not hold the selection, and a
        ///     refresh of the list waits. That refresh raises the list, and the end of
        ///     its raise gives the selection.
        /// </summary>
        /// <remarks>
        ///     The coming list need not hold this selection. A newer selection can come
        ///     with it, from another thread. The control then gets the two in sequence,
        ///     and never a selection that its list does not hold.
        /// </remarks>
        private bool AListIsComing(TOption selection) =>
            this.kind.TryGetValue(option: selection, value: out T item)
            && this.items.RefreshWaits
            && this.IndexOf(list: this.screenList ?? this.items.Value, item: item) < 0;

        private TOption ReadSelected()
        {
            TOption value = this.selected.Value;

            if (this.selectedWaits)
            {
                return this.shown;
            }

            this.shown = value;
            this.hasShown = true;

            return value;
        }

        private void WriteSelected(TOption value)
        {
            this.writeCanStayOut = this.itemsRaises > 0
                && (this.chooseSelection != null
                    || !this.kind.TryGetValue(option: value, value: out _)
                    || (this.beforeApplies && this.OptionsEqual(x: value, y: this.before)));

            this.shown = value;
            this.hasShown = true;

            if (this.selectedRaises > 0)
            {
                this.echoWaits = true;
                this.echoSelection = this.raisedSelection;
            }

            try
            {
                this.selected.Value = value;
            }
            finally
            {
                this.writeCanStayOut = false;
            }
        }

        /// <summary>
        ///     The write of the two-way value. It runs in the transaction of the write.
        ///     Thus, the graph cannot change between the test and the send.
        /// </summary>
        private void WriteFromView(TOption value)
        {
            if (this.writeCanStayOut)
            {
                if (this.chooseSelection != null)
                {
                    return;
                }

                TOption graphSelection = this.stateCell.SampleImpl().Selection;

                if (this.kind.TryGetValue(option: graphSelection, value: out _)
                    && !(this.beforeApplies && this.OptionsEqual(x: graphSelection, y: this.before)))
                {
                    return;
                }
            }

            // A write of the raise of the list that goes to the graph is a choice, and not an answer
            // to the new list. Thus, the old item of the control is a choice again after it.
            if (this.itemsRaises > 0)
            {
                this.beforeApplies = false;
            }

            this.write(value);
        }

        /// <summary>
        ///     True where two selections are the same. The cell of the selection fires only
        ///     where the selection changes: not for a new list that keeps it, and one time for
        ///     a correction. A new object of the list is a change, thus an item of a reference
        ///     type must be the same object.
        /// </summary>
        private bool IsTheSameSelection(TOption x, TOption y)
        {
            bool xHasItem = this.kind.TryGetValue(option: x, value: out T xItem);
            bool yHasItem = this.kind.TryGetValue(option: y, value: out T yItem);

            return xHasItem == yHasItem
                && (!xHasItem || (this.comparer.Equals(x: xItem, y: yItem) && IsSame(found: xItem, given: yItem)));
        }

        private bool OptionsEqual(TOption x, TOption y)
        {
            bool xHasItem = this.kind.TryGetValue(option: x, value: out T xItem);
            bool yHasItem = this.kind.TryGetValue(option: y, value: out T yItem);

            return xHasItem == yHasItem && (!xHasItem || this.comparer.Equals(x: xItem, y: yItem));
        }

        private bool TryFind(IReadOnlyList<T> list, T item, out T found)
        {
            int index = this.IndexOf(list: list, item: item);

            // ReSharper disable once NullableWarningSuppressionIsUsed - Never read where the index is -1.
            found = index < 0 ? default! : list[index];

            return index >= 0;
        }

        private int IndexOf(IReadOnlyList<T> list, T item)
        {
            // ReSharper disable once ForCanBeConvertedToForeach - A foreach on the interface allocates an enumerator.
            for (int i = 0; i < list.Count; i++)
            {
                if (this.comparer.Equals(x: list[i], y: item))
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>A list and its valid selection, and if the given sink needs that selection.</summary>
        private readonly struct SelectionState(IReadOnlyList<T> list, TOption selection, bool correction)
        {
            internal IReadOnlyList<T> List { get; } = list;

            internal TOption Selection { get; } = selection;

            internal bool Correction { get; } = correction;
        }

        /// <summary>Compares two selections with the comparer of the items.</summary>
        // ReSharper disable once InheritdocConsiderUsage
        private sealed class OptionComparer : IEqualityComparer<TOption>
        {
            private readonly BindableSelection<T, TOption> pair;

            internal OptionComparer(BindableSelection<T, TOption> pair) => this.pair = pair;

            // ReSharper disable NullableWarningSuppressionIsUsed - The option of each language is a value that the kind reads.
            public bool Equals(TOption? x, TOption? y) => this.pair.OptionsEqual(x: x!, y: y!);
            // ReSharper restore NullableWarningSuppressionIsUsed

            public int GetHashCode(TOption obj) =>
                this.pair.kind.TryGetValue(option: obj, value: out T item) && item is not null
                    ? this.pair.comparer.GetHashCode(item)
                    : 0;
        }

        /// <summary>The list, as the control sees it.</summary>
        // ReSharper disable once InheritdocConsiderUsage
        private sealed class ItemsView : IOneWayBindableValue<IReadOnlyList<T>>
        {
            private readonly BindableSelection<T, TOption> pair;

            internal ItemsView(BindableSelection<T, TOption> pair) => this.pair = pair;

            /// <inheritdoc />
            public IReadOnlyList<T> Value => this.pair.items.Value;

            /// <inheritdoc />
            public Cell<IReadOnlyList<T>> Cell => this.pair.items.Cell;

            /// <inheritdoc />
            public event PropertyChangedEventHandler? PropertyChanged;

            /// <inheritdoc />
            // A dispose of the view disposes the pair.
            public void Dispose() => this.pair.Dispose();

            internal void Raise() => this.PropertyChanged?.Invoke(sender: this, e: ValueChangedEventArgs);

            internal void ClearHandlers() => this.PropertyChanged = null;
        }

        /// <summary>The selection in the type of the graph, as a control sees it.</summary>
        // ReSharper disable once InheritdocConsiderUsage
        private sealed class OptionView : ITwoWayBindableValue<TOption>
        {
            private readonly BindableSelection<T, TOption> pair;

            internal OptionView(BindableSelection<T, TOption> pair) => this.pair = pair;

            /// <inheritdoc />
            public TOption Value
            {
                get => this.pair.ReadSelected();
                set => this.pair.WriteSelected(value);
            }

            /// <inheritdoc />
            public Cell<TOption> Cell => this.pair.selected.Cell;

            /// <inheritdoc />
            public event PropertyChangedEventHandler? PropertyChanged;

            /// <inheritdoc />
            // A dispose of the view disposes the pair.
            public void Dispose() => this.pair.Dispose();

            internal void Raise() => this.PropertyChanged?.Invoke(sender: this, e: ValueChangedEventArgs);

            internal void ClearHandlers() => this.PropertyChanged = null;
        }

        /// <summary>
        ///     The selection as null or an item, for the selected item of a control. A
        ///     write of an object that is not an item is no selection.
        /// </summary>
        // ReSharper disable once InheritdocConsiderUsage
        private sealed class ObjectView : ITwoWayBindableValue<object?>
        {
            private readonly BindableSelection<T, TOption> pair;

            internal ObjectView(BindableSelection<T, TOption> pair, Cell<object?> cell)
            {
                this.pair = pair;
                this.Cell = cell;
            }

            /// <inheritdoc />
            public object? Value
            {
                get => this.pair.ToObject(this.pair.ReadSelected());
                set => this.pair.WriteSelected(this.pair.FromObject(value));
            }

            /// <inheritdoc />
            public Cell<object?> Cell { get; }

            /// <inheritdoc />
            public event PropertyChangedEventHandler? PropertyChanged;

            /// <inheritdoc />
            // A dispose of the view disposes the pair.
            public void Dispose() => this.pair.Dispose();

            internal void Raise() => this.PropertyChanged?.Invoke(sender: this, e: ValueChangedEventArgs);

            internal void ClearHandlers() => this.PropertyChanged = null;
        }

        /// <summary>Compares two lists by reference, and not by their items.</summary>
        // ReSharper disable once InheritdocConsiderUsage
        private sealed class SameList : IEqualityComparer<IReadOnlyList<T>>
        {
            internal static readonly SameList Instance = new();

            public bool Equals(IReadOnlyList<T>? x, IReadOnlyList<T>? y) => ReferenceEquals(objA: x, objB: y);

            public int GetHashCode(IReadOnlyList<T> obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
