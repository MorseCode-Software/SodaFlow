using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel;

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
    ///     Shows a list and its valid selection in the graph as a bindable pair. The
    ///     choices of the user go to the selection as requests.
    /// </summary>
    /// <param name="selection">The list and its selection in the graph.</param>
    /// <param name="scheduler">Moves notifications to the binding thread.</param>
    /// <param name="handleWriteFailure">Gets each write that the graph threw on.</param>
    internal static ISelectionCore<T, TOption> ToSelectionImpl<T, TOption>(
        this ISingleSelectionCore<T, TOption> selection,
        IBindingScheduler scheduler,
        Action<BindableWriteFailure>? handleWriteFailure = null)
    {
        ThrowHelper.ThrowIfNull(argument: selection, paramName: nameof(selection));
        ThrowHelper.ThrowIfNull(argument: scheduler, paramName: nameof(scheduler));

        return new BindableSelection<T, TOption>(
            source: selection,
            scheduler: scheduler,
            handleWriteFailure: handleWriteFailure);
    }

    /// <summary>A list and its selection, as one pair.</summary>
    /// <remarks>
    ///     <para>
    ///         The selection of the graph is always valid. See SingleSelectionCore in the
    ///         core package. A write of the view is a request to that selection.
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

        /// <summary>The list and its valid selection in the graph.</summary>
        private readonly ISingleSelectionCore<T, TOption> source;

        private readonly SelectionOptionKind<T, TOption> kind;

        private readonly IEqualityComparer<T> comparer;

        /// <summary>True where a callback keeps the selection from going empty.</summary>
        private readonly bool hasFallback;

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
        ///     True after the pair raised a refused selection one more time. A second refusal
        ///     of the same selection then ends the raises. A new selection, or a write outside
        ///     a raise, clears it.
        /// </summary>
        private bool echoRepeated;

        /// <summary>
        ///     True only while the setter of the selection runs a write that can stay
        ///     out. A write that waits for an open transaction runs after the setter.
        ///     Then this is false, and the write goes to the graph.
        /// </summary>
        private bool writeCanStayOut;

        internal BindableSelection(
            ISingleSelectionCore<T, TOption> source,
            IBindingScheduler scheduler,
            Action<BindableWriteFailure>? handleWriteFailure)
        {
            this.source = source;
            this.kind = source.Kind;
            this.comparer = source.GivenComparer ?? EqualityComparer<T>.Default;
            this.hasFallback = source.HasFallback;
            this.before = this.kind.None;
            this.shown = this.kind.None;
            this.raisedSelection = this.kind.None;
            this.echoSelection = this.kind.None;

            this.items = new OneWayBindableValue<IReadOnlyList<T>>(
                cell: source.ItemsCell,
                scheduler: scheduler,
                comparer: SameList.Instance);

            try
            {
                this.selected = new TwoWayBindableValue<TOption>(
                    cell: source.SelectedCell,
                    write: this.WriteFromView,
                    scheduler: scheduler,
                    comparer: new OptionComparer(this),
                    handleWriteFailure: handleWriteFailure);
            }
            catch
            {
                // The pair does not exist for the caller. Thus, it disposes the list here.
                this.items.Dispose();

                throw;
            }

            this.itemsView = new ItemsView(this);
            this.optionView = new OptionView(this);
            this.objectView = new ObjectView(pair: this, objectCell: this.selected.Cell.MapImpl(this.ToObject));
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
            this.selected.Dispose();
            this.items.Dispose();
            this.itemsView.ClearHandlers();
            this.optionView.ClearHandlers();
            this.objectView.ClearHandlers();
        }

        // As in the selection of the graph: a struct by its own Equals, and an object of a class by its reference.
        private static bool IsSame(T found, T given) =>
            typeof(T).IsValueType
                ? EqualityComparer<T>.Default.Equals(x: found, y: given)
                : ReferenceEquals(objA: found, objB: given);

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
                TOption graphSelection = this.source.SelectedCell.SampleImpl();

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
            // raise with a write. Where the graph gives that selection again, as a callback does, the
            // pair raises it one time more: a handler that refused one time then takes it. A second
            // refusal of the same selection brings the same refusal again, with no end, thus the pair
            // stops there.
            if (this.echoWaits)
            {
                this.echoWaits = false;

                if (this.IsTheSameSelection(x: this.selected.Value, y: this.echoSelection))
                {
                    if (this.echoRepeated)
                    {
                        return;
                    }

                    this.echoRepeated = true;
                }
                else
                {
                    this.echoRepeated = false;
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
                && (this.hasFallback
                    || !this.kind.TryGetValue(option: value, value: out _)
                    || (this.beforeApplies && this.OptionsEqual(x: value, y: this.before)));

            this.shown = value;
            this.hasShown = true;

            if (this.selectedRaises > 0)
            {
                this.echoWaits = true;
                this.echoSelection = this.raisedSelection;
            }
            else
            {
                this.echoRepeated = false;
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
                if (this.hasFallback)
                {
                    return;
                }

                TOption graphSelection = this.source.SelectedCell.SampleImpl();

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

            this.source.Select(value);
        }

        /// <summary>
        ///     True where two selections are the same. The cell of the selection fires only
        ///     where the selection changes: not for a new list that keeps it, and one time for
        ///     a correction. A new object of the list is a change, thus an item of a reference
        ///     type must be the same object, and a struct must be equal by its own Equals.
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

        // A question to the list on the screen, which can be older than the list of the graph.
        private int IndexOf(IReadOnlyList<T> list, T item) =>
            SelectionIndex.IndexOf(list: list, item: item, givenComparer: this.source.GivenComparer);

        /// <summary>
        ///     Compares two selections as the cell of the selection does, so that the control gets a
        ///     new value of the item that the comparer finds equal.
        /// </summary>
        // ReSharper disable once InheritdocConsiderUsage
        private sealed class OptionComparer : IEqualityComparer<TOption>
        {
            private readonly BindableSelection<T, TOption> pair;

            internal OptionComparer(BindableSelection<T, TOption> pair) => this.pair = pair;

            // ReSharper disable NullableWarningSuppressionIsUsed - The option of each language is a value that the kind reads.
            public bool Equals(TOption? x, TOption? y) => this.pair.IsTheSameSelection(x: x!, y: y!);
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

            internal ObjectView(BindableSelection<T, TOption> pair, Cell<object?> objectCell)
            {
                this.pair = pair;
                this.Cell = objectCell;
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
