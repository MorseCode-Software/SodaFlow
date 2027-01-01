using System;
using System.Collections.Generic;

namespace SodaFlow;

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

/// <summary>
///     A list that finds an item with no search, as the key order of a collection view
///     does. A selection asks the list where the caller gave no comparer of its own.
/// </summary>
/// <typeparam name="T">The type of an item.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal interface IIndexedItems<in T>
{
    /// <summary>The index of <paramref name="value" /> in this version of the list, or -1.</summary>
    int IndexOf(T value);
}

/// <summary>Finds an item in a list, for a selection and for its bindable.</summary>
internal static class SelectionIndex
{
    /// <summary>
    ///     The index of <paramref name="item" /> in <paramref name="list" />, or -1. A list
    ///     that implements <see cref="IIndexedItems{T}" /> answers itself, where the caller
    ///     gave no comparer. Each other case searches with the comparer.
    /// </summary>
    internal static int IndexOf<T>(IReadOnlyList<T> list, T item, IEqualityComparer<T>? givenComparer)
    {
        // ReSharper disable once SuspiciousTypeConversion.Global - The key order of a collection view implements both later.
        if (givenComparer == null && list is IIndexedItems<T> indexed)
        {
            return indexed.IndexOf(item);
        }

        IEqualityComparer<T> comparer = givenComparer ?? EqualityComparer<T>.Default;

        // ReSharper disable once ForCanBeConvertedToForeach - A foreach on the interface allocates an enumerator.
        for (int i = 0; i < list.Count; i++)
        {
            if (comparer.Equals(x: list[i], y: item))
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>
///     A list and its valid selection in the graph, as the bindable packages see it.
///     The public type of each language package implements it.
/// </summary>
/// <typeparam name="T">The type of an item.</typeparam>
/// <typeparam name="TOption">The type of a selection in the graph.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal interface ISingleSelectionCore<T, TOption>
{
    /// <summary>The list.</summary>
    Cell<IReadOnlyList<T>> ItemsCell { get; }

    /// <summary>The selection. It is always an item of the list, or no selection.</summary>
    Cell<TOption> SelectedCell { get; }

    /// <summary>How the language package shows a selection.</summary>
    SelectionOptionKind<T, TOption> Kind { get; }

    /// <summary>The comparer of two items that the caller gave, or null for the default comparer.</summary>
    IEqualityComparer<T>? GivenComparer { get; }

    /// <summary>True where a callback keeps the selection from going empty.</summary>
    bool HasFallback { get; }

    /// <summary>
    ///     Sends a request of the user. Call it in a transaction or with none open. A
    ///     request of the user wins over a request of the graph in the same transaction.
    /// </summary>
    void Select(TOption selection);
}

/// <summary>A list and its valid selection in the graph, generic in the option type of a language package.</summary>
/// <remarks>
///     <para>
///         The only state is the valid selection. A change of the list or a request
///         makes a new state, in the transaction of the change: the requested
///         selection where the list holds it, as the object of the list. Otherwise, the
///         item of the callback where the list is not empty, or no selection. A change
///         of the list alone judges the selection that the state holds against the new
///         list.
///     </para>
///     <para>
///         The first state is a lazy sample that the transaction forces at its close.
///         Thus, a selection can be built in a loop block, and the callback never runs
///         in the call.
///     </para>
/// </remarks>
/// <typeparam name="T">The type of an item.</typeparam>
/// <typeparam name="TOption">The type of a selection in the graph.</typeparam>
// ReSharper disable once InheritdocConsiderUsage
internal sealed class SingleSelectionCore<T, TOption> : ISingleSelectionCore<T, TOption>
{
    /// <summary>The requests of the user. A later request of one transaction wins.</summary>
    private readonly StreamSink<TOption> userRequestsStreamSink =
        StreamInternal.CreateSinkImpl<TOption>(static (_, later) => later);

    private readonly Func<IReadOnlyList<T>, IReadOnlyList<T>, TOption, int, T>? chooseSelection;

    internal SingleSelectionCore(
        Cell<IReadOnlyList<T>> itemsCell,
        TOption initialSelection,
        Stream<TOption>? selectionsStream,
        SelectionOptionKind<T, TOption> kind,
        IEqualityComparer<T>? comparer,
        Func<IReadOnlyList<T>, IReadOnlyList<T>, TOption, int, T>? chooseSelection)
    {
        this.ItemsCell = itemsCell;
        this.Kind = kind;
        this.GivenComparer = comparer;
        this.Comparer = comparer ?? EqualityComparer<T>.Default;
        this.chooseSelection = chooseSelection;

        Stream<TOption> requestsStream = selectionsStream == null
            ? this.userRequestsStreamSink
            : this.userRequestsStreamSink.OrElseImpl(selectionsStream);

        Stream<Change> changesStream = itemsCell.UpdatesImpl
            .MapImpl(static list => new Change(list: list, hasRequest: false, request: default))
            .MergeImpl(
                stream: requestsStream.MapImpl(static request => new Change(list: null, hasRequest: true, request: request)),
                f: static (listChange, requestChange) =>
                    new Change(list: listChange.List, hasRequest: true, request: requestChange.Request));

        Cell<SelectionState> stateCell = changesStream.AccumLazyImpl(
            initialState: new LazySample<SelectionState>(_ =>
            {
                IReadOnlyList<T> list = itemsCell.SampleImpl();

                return this.Decide(
                    list: list,
                    given: initialSelection,
                    previous: new SelectionState(list: list, selection: kind.None));
            }),
            f: (change, previous) => this.Decide(
                list: change.List ?? previous.List,
                // ReSharper disable once NullableWarningSuppressionIsUsed - A change with a request has its request.
                given: change.HasRequest ? change.Request! : previous.Selection,
                previous: previous));

        this.SelectedCell = stateCell.MapImpl(static state => state.Selection).CalmImpl(this.IsTheSameSelection);
    }

    /// <inheritdoc />
    public Cell<IReadOnlyList<T>> ItemsCell { get; }

    /// <inheritdoc />
    public Cell<TOption> SelectedCell { get; }

    /// <inheritdoc />
    public SelectionOptionKind<T, TOption> Kind { get; }

    /// <inheritdoc />
    public IEqualityComparer<T>? GivenComparer { get; }

    /// <summary>The comparer of two items: the given comparer, or the default comparer.</summary>
    private IEqualityComparer<T> Comparer { get; }

    /// <inheritdoc />
    public bool HasFallback => this.chooseSelection != null;

    /// <inheritdoc />
    public void Select(TOption selection) => this.userRequestsStreamSink.SendImpl(selection);

    // A struct is the same where its own Equals finds it equal, and an object of a class is the same where it is the same
    // object. A comparer by id thus lets the new value of a struct with the same id through.
    private static bool IsSame(T found, T given) =>
        typeof(T).IsValueType
            ? EqualityComparer<T>.Default.Equals(x: found, y: given)
            : ReferenceEquals(objA: found, objB: given);

    /// <summary>
    ///     Gives the valid state for a list and a given selection, in the transaction of
    ///     the change. <paramref name="previous" /> is the state before that transaction.
    /// </summary>
    private SelectionState Decide(IReadOnlyList<T> list, TOption given, SelectionState previous)
    {
        TOption lost = this.Kind.None;
        int lostIndex = -1;

        if (this.Kind.TryGetValue(option: given, value: out T givenItem))
        {
            int index = this.IndexOf(list: list, item: givenItem);

            if (index >= 0)
            {
                // The object of the list, also where an equal object was given.
                return new SelectionState(list: list, selection: this.Kind.Some(list[index]));
            }

            lost = given;
            lostIndex = this.IndexOf(list: previous.List, item: givenItem);
        }

        if (this.chooseSelection == null || list.Count == 0)
        {
            return new SelectionState(list: list, selection: this.Kind.None);
        }

        T chosen = this.chooseSelection(arg1: list, arg2: previous.List, arg3: lost, arg4: lostIndex);
        int chosenIndex = this.IndexOf(list: list, item: chosen);

        if (chosenIndex < 0)
        {
            throw new InvalidOperationException(
                $"The callback of the selection gave {chosen}, and the list does not hold it. The callback must give "
                + "an item of the list that it gets.");
        }

        return new SelectionState(list: list, selection: this.Kind.Some(list[chosenIndex]));
    }

    /// <summary>
    ///     True where two selections are the same. The cell of the selection fires only
    ///     where the selection changes: not for a new list that keeps it. A new object
    ///     of the list is a change, thus an item of a reference type must be the same
    ///     object, and a struct must be equal by its own Equals.
    /// </summary>
    private bool IsTheSameSelection(TOption x, TOption y)
    {
        bool xHasItem = this.Kind.TryGetValue(option: x, value: out T xItem);
        bool yHasItem = this.Kind.TryGetValue(option: y, value: out T yItem);

        return xHasItem == yHasItem
            && (!xHasItem || (this.Comparer.Equals(x: xItem, y: yItem) && IsSame(found: xItem, given: yItem)));
    }

    private int IndexOf(IReadOnlyList<T> list, T item) =>
        SelectionIndex.IndexOf(list: list, item: item, givenComparer: this.GivenComparer);

    /// <summary>A change of the list, a request, or both, in one transaction.</summary>
    private readonly struct Change(IReadOnlyList<T>? list, bool hasRequest, TOption? request)
    {
        /// <summary>The new list, or null where the list did not change.</summary>
        internal IReadOnlyList<T>? List { get; } = list;

        internal bool HasRequest { get; } = hasRequest;

        internal TOption? Request { get; } = request;
    }

    /// <summary>A list and its valid selection.</summary>
    private readonly struct SelectionState(IReadOnlyList<T> list, TOption selection)
    {
        internal IReadOnlyList<T> List { get; } = list;

        internal TOption Selection { get; } = selection;
    }
}
