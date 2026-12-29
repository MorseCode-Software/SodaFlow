using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel;

internal static partial class BindableCoreExtensionMethods
{
    /// <summary>
    ///     Shows a list cell and a cell sink as a list and its selection, as one pair.
    ///     The view writes the selection into the sink.
    /// </summary>
    internal static IBindableSelection<T> ToSelectionImpl<T>(
        this Cell<IReadOnlyList<T>> itemsCell,
        CellSink<T> selectedCellSink,
        IBindingScheduler scheduler,
        IEqualityComparer<T>? comparer = null,
        Action<BindableWriteFailure>? handleWriteFailure = null)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectedCellSink, paramName: nameof(selectedCellSink));
        ThrowHelper.ThrowIfNull(argument: scheduler, paramName: nameof(scheduler));

        return new BindableSelection<T>(
            itemsCell: itemsCell,
            selectedCell: selectedCellSink,
            write: selectedCellSink.SendImpl,
            scheduler: scheduler,
            comparer: comparer,
            handleWriteFailure: handleWriteFailure);
    }

    /// <summary>
    ///     Shows a list cell and a selection cell as a list and its selection, as one
    ///     pair. The view writes the selection into <paramref name="editsStreamSink" />.
    /// </summary>
    internal static IBindableSelection<T> ToSelectionImpl<T>(
        this Cell<IReadOnlyList<T>> itemsCell,
        Cell<T> selectedCell,
        StreamSink<T> editsStreamSink,
        IBindingScheduler scheduler,
        IEqualityComparer<T>? comparer = null,
        Action<BindableWriteFailure>? handleWriteFailure = null)
    {
        ThrowHelper.ThrowIfNull(argument: itemsCell, paramName: nameof(itemsCell));
        ThrowHelper.ThrowIfNull(argument: selectedCell, paramName: nameof(selectedCell));
        ThrowHelper.ThrowIfNull(argument: editsStreamSink, paramName: nameof(editsStreamSink));
        ThrowHelper.ThrowIfNull(argument: scheduler, paramName: nameof(scheduler));

        return new BindableSelection<T>(
            itemsCell: itemsCell,
            selectedCell: selectedCell,
            write: editsStreamSink.SendImpl,
            scheduler: scheduler,
            comparer: comparer,
            handleWriteFailure: handleWriteFailure);
    }

    /// <summary>
    ///     A list and its selection, as one pair. The pair owns a one-way value of the
    ///     list and a two-way value of the selection, and shows each through a view of
    ///     its own. Thus, the pair knows when each raise starts and ends.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A write of the selection stays out of the graph only where all of these
    ///         hold. The list raises now. The write is null, or the selection that the
    ///         pair showed when the outermost raise of the list started ("before"). The
    ///         graph's newest selection is not null, is not "before", and is in the
    ///         graph's newest list. Each other write goes to the graph.
    ///     </para>
    ///     <para>
    ///         A control writes such a value when it gets a new list that does not hold
    ///         its item. The last test reads the graph in the transaction of the write.
    ///         Thus, a send of another thread cannot come between the test and the send.
    ///     </para>
    ///     <para>
    ///         The pair delays a raise of the selection while the list raises, and while
    ///         a list comes that the screen does not have yet. Thus, the control has the
    ///         list before it gets the selection. During the delay, the selection gives
    ///         the value that the pair showed before. The delayed raise gives the graph's
    ///         value at that time.
    ///     </para>
    ///     <para>
    ///         The comparer of the pair applies to the items. Two lists compare by
    ///         reference, thus a new list object always raises the list. Only the
    ///         binding thread touches the fields that are not read-only, except
    ///         <see cref="disposed" />.
    ///     </para>
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class BindableSelection<T> : IBindableSelection<T>
    {
        /// <summary>This is cached, thus each notification makes no allocation.</summary>
        // ReSharper disable once StaticMemberInGenericType - Each T gets one instance. It is read-only, thus that is safe.
        private static readonly PropertyChangedEventArgs ValueChangedEventArgs = new("Value");

        private readonly OneWayBindableValue<IReadOnlyList<T>> items;

        private readonly TwoWayBindableValue<T> selected;

        private readonly Action<T> write;

        private readonly IEqualityComparer<T> comparer;

        private readonly ItemsView itemsView;

        private readonly SelectedView selectedView;

        private int disposed;

        /// <summary>The depth of the raises of the list. Zero outside them.</summary>
        private int itemsRaises;

        /// <summary>What the pair showed as the selection when the outermost raise of the list started.</summary>
        private T before;

        /// <summary>
        ///     The list of the last raise of the list that ended. Null until that first
        ///     raise ends. Then the initial list is on the screen.
        /// </summary>
        private IReadOnlyList<T>? screenList;

        /// <summary>True while a raise of the selection waits for the raise of its list.</summary>
        private bool selectedWaits;

        /// <summary>The last selection that the control got or wrote. See <see cref="hasShown" />.</summary>
        private T shown;

        /// <summary>True after the control got or wrote a selection.</summary>
        private bool hasShown;

        /// <summary>
        ///     True only while the setter of the selection runs a write that can stay
        ///     out. A write that waits for an open transaction runs after the setter.
        ///     Then this is false, and the write goes to the graph.
        /// </summary>
        private bool writeCanStayOut;

        internal BindableSelection(
            Cell<IReadOnlyList<T>> itemsCell,
            Cell<T> selectedCell,
            Action<T> write,
            IBindingScheduler scheduler,
            IEqualityComparer<T>? comparer,
            Action<BindableWriteFailure>? handleWriteFailure)
        {
            this.write = write;
            this.comparer = comparer ?? EqualityComparer<T>.Default;

            // ReSharper disable NullableWarningSuppressionIsUsed - Never read before a write. The raise of the list
            // writes before, and a raise or a write of the selection writes shown.
            this.before = default!;
            this.shown = default!;
            // ReSharper restore NullableWarningSuppressionIsUsed

            this.items = new OneWayBindableValue<IReadOnlyList<T>>(
                cell: itemsCell,
                scheduler: scheduler,
                comparer: SameList.Instance);

            try
            {
                this.selected = new TwoWayBindableValue<T>(
                    cell: selectedCell,
                    write: this.WriteFromView,
                    scheduler: scheduler,
                    comparer: this.comparer,
                    handleWriteFailure: handleWriteFailure);
            }
            catch
            {
                // The pair does not exist for the caller. Thus, it disposes the list here.
                this.items.Dispose();

                throw;
            }

            this.itemsView = new ItemsView(this);
            this.selectedView = new SelectedView(this);
            this.items.PropertyChanged += this.OnItemsChanged;
            this.selected.PropertyChanged += this.OnSelectedChanged;
        }

        /// <inheritdoc />
        public IOneWayBindableValue<IReadOnlyList<T>> Items => this.itemsView;

        /// <inheritdoc />
        public ITwoWayBindableValue<T> Selected => this.selectedView;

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
            this.selectedView.ClearHandlers();
        }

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

            // A refresh that waits raises the selection when it runs, with the value of the graph.
            // Until then, the two-way value holds the write of the control.
            if (!this.selectedWaits || this.selected.RefreshWaits)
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

            if (this.hasShown && (this.itemsRaises > 0 || this.AListIsComing(this.selected.Value)))
            {
                this.selectedWaits = true;

                return;
            }

            this.selectedWaits = false;
            this.RaiseSelected();
        }

        private void RaiseSelected()
        {
            this.shown = this.selected.Value;
            this.hasShown = true;
            this.selectedView.Raise();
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
        private bool AListIsComing(T selection) =>
            selection is not null
            && this.items.RefreshWaits
            && !this.Holds(list: this.screenList ?? this.items.Value, item: selection);

        private T ReadSelected()
        {
            T value = this.selected.Value;

            if (this.selectedWaits)
            {
                return this.shown;
            }

            this.shown = value;
            this.hasShown = true;

            return value;
        }

        private void WriteSelected(T value)
        {
            this.writeCanStayOut = this.itemsRaises > 0 && (value is null || this.comparer.Equals(x: value, y: this.before));
            this.shown = value;
            this.hasShown = true;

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
        private void WriteFromView(T value)
        {
            if (this.writeCanStayOut)
            {
                T graphSelection = this.selected.Cell.SampleImpl();

                if (graphSelection is not null
                    && !this.comparer.Equals(x: graphSelection, y: this.before)
                    && this.Holds(list: this.items.Cell.SampleImpl(), item: graphSelection))
                {
                    return;
                }
            }

            this.write(value);
        }

        private bool Holds(IReadOnlyList<T> list, T item)
        {
            // ReSharper disable once ForCanBeConvertedToForeach - A foreach on the interface allocates an enumerator.
            // ReSharper disable once LoopCanBeConvertedToQuery - A query allocates also.
            for (int i = 0; i < list.Count; i++)
            {
                if (this.comparer.Equals(x: list[i], y: item))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The list, as the control sees it.</summary>
        // ReSharper disable once InheritdocConsiderUsage
        private sealed class ItemsView : IOneWayBindableValue<IReadOnlyList<T>>
        {
            private readonly BindableSelection<T> pair;

            internal ItemsView(BindableSelection<T> pair) => this.pair = pair;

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

        /// <summary>The selection, as the control sees it.</summary>
        // ReSharper disable once InheritdocConsiderUsage
        private sealed class SelectedView : ITwoWayBindableValue<T>
        {
            private readonly BindableSelection<T> pair;

            internal SelectedView(BindableSelection<T> pair) => this.pair = pair;

            /// <inheritdoc />
            public T Value
            {
                get => this.pair.ReadSelected();
                set => this.pair.WriteSelected(value);
            }

            /// <inheritdoc />
            public Cell<T> Cell => this.pair.selected.Cell;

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
