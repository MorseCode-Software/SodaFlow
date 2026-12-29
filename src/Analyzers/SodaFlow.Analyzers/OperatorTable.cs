using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace SodaFlow.Analyzers;

/// <summary>
///     What an operator does with the pending bit, the linked bit, and the
///     content of its inputs. <see cref="LoopStateEvaluator" /> applies the rule.
/// </summary>
internal enum OperatorRule
{
    /// <summary>
    ///     No row. The result keeps the state of its inputs where its type can
    ///     hold one.
    /// </summary>
    Default,

    /// <summary>
    ///     The lambda runs in the block, and the result is what the lambda
    ///     returns.
    /// </summary>
    RunsNow,

    /// <summary>
    ///     A read of the current value. The result is the value that the receiver
    ///     holds, with the state of that value.
    /// </summary>
    Read,

    /// <summary>
    ///     A deferred read of the receiver. Pending when the receiver is, with no
    ///     link.
    /// </summary>
    SampleLazy,

    /// <summary>A map of a lazy sample. Pending when the receiver is, with no link.</summary>
    MapLazy,

    /// <summary>
    ///     A map of a stream. Linked when the receiver is, and the content is
    ///     what the function returns.
    /// </summary>
    MapStream,

    /// <summary>
    ///     A map of a cell or behavior. Pending and linked as the receiver, and
    ///     the content is what the function returns.
    /// </summary>
    MapValue,

    /// <summary>
    ///     A lift of lazy samples. Pending when any input is, with no link, and
    ///     the content is what the function returns.
    /// </summary>
    LiftLazy,

    /// <summary>
    ///     A lift of cells or behaviors. Pending and linked when any input is, and
    ///     the content is what the function returns.
    /// </summary>
    LiftValue,

    /// <summary>
    ///     The same values as the receiver, as a calm cell or a sink as a cell
    ///     has. Pending and linked as the receiver, with its content.
    /// </summary>
    SameValues,

    /// <summary>
    ///     The receiver itself, as <c>AsStreamSink</c> gives. The result has the
    ///     state and the objects of the receiver.
    /// </summary>
    Receiver,

    /// <summary>
    ///     A cell or behavior from cells or behaviors. Pending and linked when
    ///     any input is, and the content is what the functions in the cell of
    ///     functions return.
    /// </summary>
    Combine,

    /// <summary>
    ///     A switch to a cell or behavior. Pending and linked through the outer
    ///     and through its content.
    /// </summary>
    SwitchValue,

    /// <summary>A switch to a stream. Linked through the content of the outer only.</summary>
    SwitchStream,

    /// <summary>A hold. Linked when the stream is, and the value is content.</summary>
    Hold,

    /// <summary>
    ///     A hold or fold from a lazy sample. Pending when the sample is, linked
    ///     when the stream is.
    /// </summary>
    HoldLazy,

    /// <summary>A constant from a lazy sample. Pending when the sample is.</summary>
    ConstantLazy,

    /// <summary>A constant or a sink. The value given is content.</summary>
    Content,

    /// <summary>
    ///     A fold with a given value. Linked when the stream is. The content of
    ///     an accumulation is its initial state and what its function returns.
    /// </summary>
    Fold,

    /// <summary>
    ///     The updates or values of a cell or behavior. Linked when the source
    ///     is.
    /// </summary>
    Updates,

    /// <summary>
    ///     A stream that fires a given value. Linked when the receiver is, and
    ///     the value is content.
    /// </summary>
    MapTo,

    /// <summary>
    ///     A stream from the receiver. Linked when the receiver is. A cell
    ///     argument is sampled, not linked.
    /// </summary>
    StreamFromReceiver,

    /// <summary>
    ///     A snapshot. It links when the receiver links, as with
    ///     <see cref="StreamFromReceiver" />. It fires what its function returns,
    ///     or else the value of its cell.
    /// </summary>
    Snapshot,

    /// <summary>
    ///     A stream from the receiver that takes the updates of each cell or
    ///     behavior also. Linked when any input is.
    /// </summary>
    SnapshotLatest,

    /// <summary>
    ///     A merge of streams. Linked when any stream input is. The content is
    ///     the content of each stream, and what the function returns.
    /// </summary>
    MergeStreams,

    /// <summary>
    ///     A merge of one stream from each item of the collection that a cell
    ///     holds. Linked when a stream that the selector returns is, as with
    ///     <see cref="SwitchStream" />, and not when the cell is. A new collection
    ///     takes effect at the commit.
    /// </summary>
    MergeItemStreams,

    /// <summary>
    ///     A bindable action. It has the state of its inputs, as with
    ///     <see cref="Default" />. Its firings have the state of its sink only, and
    ///     its enablement has the state of its cell.
    /// </summary>
    BindableAction,

    /// <summary>
    ///     A reactive collection. It samples its cell of initial items lazily and
    ///     does not listen to it. Thus, only a pending cell of initial items makes
    ///     it pending, and only a linked edit stream links it. The items in a list
    ///     are content.
    /// </summary>
    CollectionCreate,

    /// <summary>
    ///     An update of a collection, or a stream of updates. It has the state of
    ///     its inputs, as with <see cref="Default" />, and also what each
    ///     transform returns after the close.
    /// </summary>
    CollectionUpdate,

    /// <summary>
    ///     A deferred function. Pending when the function reads a pending value,
    ///     and the content is what the function returns.
    /// </summary>
    DeferLazy,

    /// <summary>
    ///     A fold of a collection, or a collection with the states that a function
    ///     gives. It samples the snapshot of the receiver lazily, at the close of
    ///     the transaction, and runs its functions there and at each change after
    ///     it. Thus, it reads nothing and runs nothing in the call. The result
    ///     keeps the state of the inputs, as with <see cref="Default" />.
    /// </summary>
    FoldCollection,

    /// <summary>
    ///     A defer, a split, or a debounce. Its firings come in a new transaction,
    ///     thus it has no link. It fires the values of its stream, or their
    ///     elements.
    /// </summary>
    Later,

    /// <summary>A new transaction, a listener, or a send. No state.</summary>
    Break
}

/// <summary>
///     The table of the library's operators: the rule for each, by name and
///     by the type of its receiver. A name with no row falls to
///     <see cref="OperatorRule.Default" />, which keeps the state of the inputs.
///     Thus, it reports too much and not too few.
/// </summary>
/// <remarks>
///     The completeness test in the analyzer's tests holds the table to the
///     public operators of the library. Each one is a row here, or is listed in
///     <see cref="DefaultIsSound" />. A new operator fails that test until it has
///     a row or that listing. That is the moment to say what it does with a loop.
/// </remarks>
internal static class OperatorTable
{
    /// <summary>The names that have a row.</summary>
    public static readonly ImmutableHashSet<string> Names =
        ImmutableHashSet.Create(
            "Run",
            "RunVoid",
            "WithCaptures",
            "WithoutCaptures",
            "Sample",
            "Value",
            "CanExecute",
            "SampleLazy",
            "Map",
            "Lift",
            "Apply",
            "Calm",
            "AsCell",
            "AsBehavior",
            "AsStream",
            "AsStreamSink",
            "Widen",
            "SwitchC",
            "SwitchB",
            "SwitchS",
            "Hold",
            "HoldLazy",
            "AccumLazy",
            "CollectLazy",
            "ConstantLazy",
            "Constant",
            "CreateSink",
            "CreateStreamSink",
            "Accum",
            "Collect",
            "Choose",
            "Updates",
            "Values",
            "MapTo",
            "Snapshot",
            "SnapshotLatest",
            "Gate",
            "Filter",
            "FilterSome",
            "Once",
            "Merge",
            "OrElse",
            "MergeStreams",
            "OrElseStreams",
            "Defer",
            "Split",
            "At",
            "Debounce",
            "Post",
            "Listen",
            "ListenOn",
            "ListenOnce",
            "ListenOnceAsync",
            "Send",
            "Loop",
            "Fold",
            "FoldByIdentity",
            "LeftJoin",
            "MapStates",
            "Union",
            "UnorderedFold",
            "UnorderedFoldByIdentity",
            "CreateBindableAction",
            "Create",
            "Update",
            "FromUpdates");

    /// <summary>
    ///     The public members of the library with no row, for which the default
    ///     is the correct rule. An operator here gives its result the state of its
    ///     inputs. None crosses a transaction or reads a current value at
    ///     construction.
    /// </summary>
    /// <remarks>
    ///     A member that is not an operator is here also, with the reason that
    ///     the default is correct for it. A property of the library that is not a
    ///     read member has the state of its owner. A result whose type cannot hold
    ///     a pending read, as a bool or a task, has no state.
    /// </remarks>
    public static readonly ImmutableHashSet<string> DefaultIsSound =
        ImmutableHashSet.Create(
            // A stream with no inputs.
            "Never",
            // The cells and streams of a reactive collection. Their input is the collection, which is
            // not a placeholder.
            "FromAdds",
            "FromRemoves",
            "FromStates",
            "IdentityCell",
            "ItemCell",
            "StateCell",
            // The views of a collection. A view is pending when its upstream is. A cell that the view
            // reads also makes the view pending. Such a cell is the criteria of a filter, the order
            // of a sort, or the limits of a slice. Filter and Map have a row for a stream or a cell.
            // The methods of those names on a collection get this rule also.
            "FilterByIdentity",
            // The groups of a collection. They keep the collection and the function, and each of their
            // operators samples the collection lazily. A cell that gives the group of a view makes the
            // view pending.
            "Group",
            "GroupBy",
            "Slice",
            "SortBy",
            "SortByArrival",
            "SortByDescending",
            "SortByIdentity",
            "SortByIdentityDescending",
            "SortByKey",
            "SortByKeyDescending",
            "Take",
            // A selection in a collection, its cells, and the view of the selected items. A selection is
            // pending when its collection is, because it samples the keys lazily for its first value. A
            // linked stream of requests links it. It enumerates its first keys in the call. Selected and
            // SelectedCell are also members of a selection of one item and of its bindable.
            "CreateMultipleSelection",
            "CreateSingleSelection",
            "IsSelectedCell",
            "Selected",
            "SelectedCell",
            // The requests of a selection, and a range of keys. Each is data, as an edit is.
            "Between",
            "Clear",
            "Deselect",
            "Replace",
            "Select",
            "SelectAll",
            "Then",
            "Toggle",
            // A bindable is pending when its cell is. A read of its value is a read of the cell.
            "CreateIsSelected",
            "CreateOneWay",
            "CreateTwoWay",
            // A pair of a list and its selection is two bindables, with the state of their cells. The
            // two selection properties are bindables of one selection. The cells of an SingleSelection have
            // the state of the selection, which SingleSelection.Create gives. The members of the argument of
            // its callback are data that holds the lists and the selection of the transaction.
            "CreateSelection",
            "ItemsCell",
            "SelectedMaybe",
            "SelectedOption",
            "PreviousItems",
            "LostSelection",
            "LostIndex",
            // The values that a collection gives: a snapshot, a change, an edit, an item, the keys
            // of a view, and the parts of each. Each is data that holds what the code or the graph
            // gave it. A read of a part runs no code of the graph and reads no cell.
            "Add",
            "Added",
            "Adds",
            "After",
            "Before",
            "ChangeFor",
            "ChangedKeys",
            "CombineWith",
            "Contains",
            "ContainsKey",
            "Count",
            "Current",
            "Empty",
            "FromIndex",
            "GetEnumerator",
            "Identities",
            "Identity",
            "Index",
            "IndexOf",
            "IsReset",
            "IsStructural",
            "Item",
            "Key",
            "Keys",
            "Lookup",
            "MoveNext",
            "NewStates",
            "Operations",
            "Pairs",
            "Remove",
            "Removed",
            "Removes",
            "State",
            "States",
            "ToIndex",
            "TryGetItem",
            "TryGetNewState",
            "TryGetState",
            "WasChanged",
            // The members that the compiler adds to a record of the library, such as Item. Equals,
            // GetHashCode, ToString, and the two operators give a bool, an int, or a string, which
            // cannot hold a pending read. Deconstruct gives the parts, as Identity and State do.
            // <Clone>$ gives a copy that holds the same parts.
            "<Clone>$",
            "Deconstruct",
            "Equals",
            "GetHashCode",
            "ToString",
            "op_Equality",
            "op_Inequality",
            // The cells and streams that a collection holds. They have the state of the collection,
            // thus a cell of a pending collection is pending.
            "ItemChangesStream",
            "KeyChangesStream",
            "KeysCell",
            "ShapeCell",
            "SnapshotCell",
            // The cell of a bindable, and the members of a bindable action, which CreateBindableAction
            // gives their own state. An event of a bindable keeps its handler and reads no cell. The
            // walk reads the handler after the transaction, where the bindable raises the event.
            "Cell",
            "FiringsStream",
            "IsEnabledCell",
            "CanExecuteChanged",
            "PropertyChanged",
            // The parts of a write that failed, which the handler of a factory gets on the binding
            // thread. Each is data that holds what the view wrote and what the graph threw. A read
            // of a part runs no code of the graph and reads no cell. Value has a row of its own.
            "Exception",
            // Execute of ICommand and Dispose of IDisposable. Each reads the enablement of a bindable
            // action, and the walk checks that read. Each other Dispose releases listeners. The Dispose
            // of a map of a collection also runs its eviction handler, after the transaction releases
            // its lock. Execute of a bindable action also posts a send of its parameter, which the
            // walk reads after the transaction. Execute of an AsyncMapStatus reads its cell in a
            // transaction of its own, after the close.
            "Dispose",
            "Execute",
            // The sort orders of a collection. Each keeps its function for a view that sorts by it.
            // An order whose function reads a pending value is pending, because each order with a
            // function is in ValueFromFunction.
            "By",
            "ByArrival",
            "ByDescending",
            "ByIdentity",
            "ByIdentityDescending",
            "ByKey",
            "ByKeyDescending",
            "ThenBy",
            "ThenByDescending",
            "ThenByIdentity",
            "ThenByIdentityDescending",
            // Listeners from listeners. A listener holds no value and has no state.
            "Append",
            "CreateComposite",
            // IsActive of a transaction reads no cell. OnStart keeps its function for the start of
            // each transaction after this one.
            "IsActive",
            "OnStart",
            // A clock and its timers. Each member gives the time, moves it, or keeps a callback for a
            // time. A timer sends into a sink, and reads no cell. Time is the behavior of the clock,
            // which no loop gives a state. RunTimersTo of a clock of the library base runs each
            // callback that is due, and the walk follows that callback.
            "Cancel",
            "Now",
            "RunTimersTo",
            "SetTimer",
            "Start",
            "Stop",
            "Time",
            // The scheduler of the binding thread. It holds no value of the graph.
            "Capture",
            "CheckAccess",
            "Immediate",
            "Instance",
            // The map of a stream through a task. MapAsync keeps its function for a firing, and its
            // status has the state of its inputs. The walk reads each result of that function as a
            // send into the sink of results after the transaction. The strategies, the results, and
            // the status of one item are data.
            "MapAsync",
            // MapAsync with no results. Its handler runs after the transaction. Its status has the
            // members of the status of MapAsync, and its Execute gives no result.
            "ListenAsync",
            "Construct",
            "FromValue",
            "IsRunning",
            "Items",
            "Parallel",
            "Queue",
            "QueuePerGroup",
            "Report",
            "Status",
            "SwitchLatest",
            "UndeliveredError",
            // The data of a custom strategy of MapAsync: an item, a value to start, a step, a result,
            // and an end. Each holds what the pipeline or the strategy gave it, and reads no cell.
            // Match and MatchVoid of an end run one of their functions in the call. Thus, each is in
            // RunsInTheCall also, and the walk follows the function.
            "AsyncStrategyResult",
            "AsyncStrategyStep",
            "AsyncToStart",
            "Failed",
            "Id",
            "IsCancelRequested",
            "Match",
            "MatchVoid",
            "Next",
            "None",
            "Publish",
            "StrategyToken",
            "Succeeded",
            // The helpers of a test of a custom strategy, in AsyncStrategyTesting. Each makes an item
            // or an entry of a queue, or calls one method of the strategy with no pipeline. None
            // opens a transaction or reads a cell.
            "Admit",
            "CreateItem",
            "CreateState",
            "OnCanceled",
            "OnCompleted",
            "Track",
            // The constructors of the library, each with the name of its type. Each keeps what it
            // gets, or makes an object of the library from it. The constructor of a timer system
            // also calls Start and Now of its implementation, and the walk follows those calls. The
            // Now of SystemClockTimerSystem calls its function of the time, and the walk follows it.
            "AsyncItem",
            "BindableFactory",
            "BindableWriteFailure",
            "CollectionEdit",
            // A group of disposables keeps the objects that Add gives it, and Add gives back its
            // object with the state of that object. The Dispose of the group disposes each of
            // those objects, and the walk reads each of those Dispose calls there. A bindable
            // action in the group reads its enablement at that Dispose.
            "DisposableGroup",
            "DeferredChainLimitException",
            "DependencyCycleException",
            "MapAsyncDeliveryException",
            "MapAsyncEndNotRecordedException",
            "SecondsTimerSystem",
            "SynchronizationContextBindingScheduler",
            "SystemClockTimerSystem",
            "TimerSystem",
            "UtcClockTimerSystem");

    /// <summary>
    ///     The library methods that run a function in the call, before the loop
    ///     closes. Each has the names of the parameters whose function it runs. An
    ///     empty set is all of them.
    /// </summary>
    /// <remarks>
    ///     Each <c>Match</c> and <c>MatchVoid</c> of the library runs the function
    ///     of the case that occurred, in the call. The public ones are of the end
    ///     of a MapAsync item.
    /// </remarks>
    private static readonly ImmutableDictionary<string, ImmutableHashSet<string>> RunsInTheCall =
        ImmutableDictionary<string, ImmutableHashSet<string>>.Empty
            .Add(key: "Run", value: ImmutableHashSet<string>.Empty)
            .Add(key: "RunVoid", value: ImmutableHashSet<string>.Empty)
            .Add(key: "WithCaptures", value: ImmutableHashSet<string>.Empty)
            .Add(key: "WithoutCaptures", value: ImmutableHashSet<string>.Empty)
            .Add(key: "Match", value: ImmutableHashSet<string>.Empty)
            .Add(key: "MatchVoid", value: ImmutableHashSet<string>.Empty);

    /// <summary>
    ///     True for a library method that runs its function one time in the call:
    ///     a transaction and a loop block. A fold of a collection runs its function
    ///     one time for each item, which can be no time.
    /// </summary>
    public static bool RunsFunctionOneTime(IMethodSymbol method) =>
        LoopStateEvaluator.OperatorName(method) is "Run" or "RunVoid" or "WithCaptures" or "WithoutCaptures";

    /// <summary>
    ///     True for a library method that does not enumerate a sequence that it
    ///     gets in the call. A reactive collection keeps the sequence of its
    ///     initial items in a constant cell. It enumerates the sequence in a lazy
    ///     sample, which the transaction forces after the close.
    /// </summary>
    public static bool EnumeratesAfterTheClose(IMethodSymbol method) =>
        method.Name == "Create" && method.ContainingType.Name == "ReactiveCollection";

    /// <summary>The names of the methods that run a function in the call.</summary>
    public static ImmutableHashSet<string> FunctionsInTheCall { get; } = RunsInTheCall.Keys.ToImmutableHashSet();

    /// <summary>
    ///     The public methods that have a function parameter and keep the
    ///     function for a firing, an edit, or a read after the call. A read in such
    ///     a function is not a read in the block.
    /// </summary>
    /// <remarks>
    ///     The completeness test in the analyzer's tests holds the two lists to
    ///     the public methods of the library with a delegate parameter. A run of
    ///     each method with a function that samples a loop is the source of this
    ///     list.
    ///     The exceptions are <c>Construct</c>, <c>Debounce</c>, <c>ListenAsync</c>,
    ///     <c>MapAsync</c>, <c>OnStart</c>, <c>SetTimer</c>, and <c>Start</c>,
    ///     whose documentation is the source.
    /// </remarks>
    public static readonly ImmutableHashSet<string> FunctionsAfterTheCall =
        ImmutableHashSet.Create(
            "Accum",
            "AccumLazy",
            "By",
            "ByDescending",
            "ByIdentity",
            "ByIdentityDescending",
            "Calm",
            "Choose",
            "Collect",
            "CollectLazy",
            "Construct",
            "Create",
            "CreateSingleSelection",
            "CreateSink",
            "CreateStreamSink",
            "Debounce",
            "Defer",
            "Filter",
            "FilterByIdentity",
            "Fold",
            "FoldByIdentity",
            "GroupBy",
            "LeftJoin",
            "Lift",
            "Listen",
            "ListenAsync",
            "ListenOn",
            "ListenOnce",
            "Map",
            "MapAsync",
            "MapStates",
            "Merge",
            "MergeStreams",
            "OnStart",
            "OrElseStreams",
            "Post",
            "SetTimer",
            "Snapshot",
            "SnapshotLatest",
            "SortBy",
            "SortByDescending",
            "SortByIdentity",
            "SortByIdentityDescending",
            "Start",
            "ThenBy",
            "ThenByDescending",
            "ThenByIdentity",
            "ThenByIdentityDescending",
            "UnorderedFold",
            "UnorderedFoldByIdentity",
            "Union",
            "Update");

    /// <summary>
    ///     The operators whose function computes the current value of the
    ///     result, each with the parameters that get that function.
    /// </summary>
    /// <remarks>
    ///     <c>Map</c>, <c>Lift</c>, and <c>Defer</c> are for a cell, a behavior,
    ///     and a lazy sample. <c>Apply</c> runs the function that its cell holds.
    ///     The filters and the sorts are the views of a collection. A fold of a
    ///     collection runs <c>select</c> and <c>add</c> over its items in a lazy
    ///     sample, for its first value. It keeps <c>subtract</c> for a change. The
    ///     <c>By</c> and <c>ThenBy</c> operators make a sort order. A view that
    ///     sorts by that order runs the function of the order, and the pending
    ///     state of the order tells the view so. A comparer and the key selector
    ///     of a collection are functions also, which the collection calls at its
    ///     first read. A function parameter that is not in this table is in
    ///     <see cref="KeptBesideTheValue" />. The completeness test in the
    ///     analyzer's tests holds the two tables to the public methods.
    /// </remarks>
    public static readonly ImmutableDictionary<string, ImmutableHashSet<string>> ValueFromFunction =
        ImmutableDictionary<string, ImmutableHashSet<string>>.Empty
            .Add(key: "Map", value: ImmutableHashSet.Create("f", "project"))
            .Add(key: "MapStates", value: ImmutableHashSet.Create("f"))
            .Add(key: "GroupBy", value: ImmutableHashSet.Create("groupSelector", "groupEqualityComparer"))
            .Add(key: "LeftJoin", value: ImmutableHashSet.Create("otherKeySelector", "f"))
            .Add(key: "Union", value: ImmutableHashSet.Create("coalesce"))
            .Add(key: "Lift", value: ImmutableHashSet.Create("f"))
            .Add(key: "Apply", value: ImmutableHashSet.Create("functionBehavior", "functionCell"))
            .Add(key: "Defer", value: ImmutableHashSet.Create("f"))
            .Add(key: "Filter", value: ImmutableHashSet.Create("predicate", "predicateCell"))
            .Add(key: "FilterByIdentity", value: ImmutableHashSet.Create("predicate", "predicateCell"))
            .Add(key: "Fold", value: ImmutableHashSet.Create("select", "add"))
            .Add(key: "FoldByIdentity", value: ImmutableHashSet.Create("select", "add"))
            .Add(key: "UnorderedFold", value: ImmutableHashSet.Create("select", "add"))
            .Add(key: "UnorderedFoldByIdentity", value: ImmutableHashSet.Create("select", "add"))
            .Add(key: "SortBy", value: ImmutableHashSet.Create("selector", "sortComparer", "keyComparer"))
            .Add(key: "SortByDescending", value: ImmutableHashSet.Create("selector"))
            .Add(key: "SortByIdentity", value: ImmutableHashSet.Create("selector", "sortComparer", "keyComparer"))
            .Add(key: "SortByIdentityDescending", value: ImmutableHashSet.Create("selector"))
            .Add(key: "By", value: ImmutableHashSet.Create("selector", "sortComparer", "keyComparer"))
            .Add(key: "ByIdentity", value: ImmutableHashSet.Create("selector", "sortComparer", "keyComparer"))
            .Add(key: "ThenBy", value: ImmutableHashSet.Create("selector", "sortComparer"))
            .Add(key: "ThenByDescending", value: ImmutableHashSet.Create("selector"))
            .Add(key: "ThenByIdentity", value: ImmutableHashSet.Create("selector", "sortComparer"))
            .Add(key: "ThenByIdentityDescending", value: ImmutableHashSet.Create("selector"))
            .Add(key: "ByDescending", value: ImmutableHashSet.Create("selector"))
            .Add(key: "ByIdentityDescending", value: ImmutableHashSet.Create("selector"))
            .Add(key: "ByKey", value: ImmutableHashSet.Create("keyComparer"))
            .Add(key: "SortByKey", value: ImmutableHashSet.Create("keyComparer"))
            .Add(key: "Create", value: ImmutableHashSet.Create("keySelector", "keyEqualityComparer", "chooseSelection", "comparer"))
            .Add(key: "CreateSingleSelection", value: ImmutableHashSet.Create("chooseSelection"));

    /// <summary>
    ///     The function parameters of an operator in
    ///     <see cref="ValueFromFunction" /> that do not compute the value. The
    ///     operator keeps such a function for a later time. Thus, a read in it does
    ///     not make the result pending.
    /// </summary>
    /// <remarks>
    ///     The map of a collection runs <c>onEvicted</c> after the transaction
    ///     that evicts an object or disposes the map, thus not in the block. A
    ///     queue per group runs <c>getGroup</c> and compares the groups at each
    ///     admission of an item. A fold of a collection runs <c>subtract</c> at
    ///     each change after its first value.
    /// </remarks>
    public static readonly ImmutableDictionary<string, ImmutableHashSet<string>> KeptBesideTheValue =
        ImmutableDictionary<string, ImmutableHashSet<string>>.Empty
            .Add(key: "Map", value: ImmutableHashSet.Create("onEvicted"))
            .Add(key: "Fold", value: ImmutableHashSet.Create("subtract"))
            .Add(key: "FoldByIdentity", value: ImmutableHashSet.Create("subtract"))
            .Add(key: "UnorderedFold", value: ImmutableHashSet.Create("subtract"))
            .Add(key: "UnorderedFoldByIdentity", value: ImmutableHashSet.Create("subtract"))
            .Add(key: "Create", value: ImmutableHashSet.Create("getGroup", "groupComparer"));

    /// <summary>
    ///     True for an operator that computes the current value of its result
    ///     with its function, at the first read of that value. A function that
    ///     samples a pending value then makes the result pending. An operator of a
    ///     stream runs its function at a firing, which is after the close.
    /// </summary>
    /// <remarks>
    ///     A sort order has no current value. It is pending because a view that
    ///     sorts by it runs its function, at the first read of the view. A comparer
    ///     that such an operator gets is a function of the operator also. Only
    ///     an argument for which <see cref="ComputesValue" /> is true can make the
    ///     result pending.
    /// </remarks>
    public static bool ComputesValueWithFunction(
        SodaFlowSymbols symbols,
        IMethodSymbol method,
        ITypeSymbol? receiverType) =>
        ValueFromFunction.ContainsKey(LoopStateEvaluator.OperatorName(method))
        && !symbols.IsStreamType(receiverType)
        && !symbols.IsStreamType(method.ReturnType);

    /// <summary>
    ///     The comparers that the library calls when code writes to its result.
    ///     The setter of a two-way bindable compares the value written with the
    ///     value that it has, in the call of the setter. The walk follows
    ///     <c>Equals</c> of such a comparer at the write.
    /// </summary>
    public static readonly ImmutableDictionary<string, ImmutableHashSet<string>> ComparersAtAWrite =
        ImmutableDictionary<string, ImmutableHashSet<string>>.Empty
            .Add(key: "CreateTwoWay", value: ImmutableHashSet.Create("comparer"));

    /// <summary>
    ///     The comparers that the library calls only at an update of an input,
    ///     which comes after the close. A calm cell compares each new value with
    ///     the last, and a one-way bindable compares at each refresh. A MapAsync
    ///     pipeline compares each value of <c>cancelMatching</c> with the input of
    ///     each tracked item, when that stream fires, and so does a ListenAsync
    ///     pipeline. A read in such a comparer is not a read in the block.
    /// </summary>
    /// <remarks>
    ///     The analyzer does not read this table. The completeness test in the
    ///     analyzer's tests checks that each comparer parameter of the library is
    ///     in one table. That is this one, <see cref="ComparersAtAWrite" />, or a
    ///     table of an operator that computes its value.
    /// </remarks>
    public static readonly ImmutableDictionary<string, ImmutableHashSet<string>> ComparersAtAnUpdate =
        ImmutableDictionary<string, ImmutableHashSet<string>>.Empty
            .Add(key: "Calm", value: ImmutableHashSet.Create("comparer"))
            .Add(key: "CreateOneWay", value: ImmutableHashSet.Create("comparer"))
            .Add(key: "MapAsync", value: ImmutableHashSet.Create("cancelMatchingComparer"))
            .Add(key: "ListenAsync", value: ImmutableHashSet.Create("cancelMatchingComparer"));

    /// <summary>
    ///     True for a parameter that gets a comparer which the library calls when
    ///     code writes to the result of the method.
    /// </summary>
    public static bool IsComparerAtAWrite(IMethodSymbol method, IParameterSymbol parameter) =>
        ComparersAtAWrite.TryGetValue(
            key: LoopStateEvaluator.OperatorName(method),
            value: out ImmutableHashSet<string>? parameters)
        && parameters.Contains(parameter.Name);

    /// <summary>
    ///     True for a sort by a selector with no comparer of the sort values. The
    ///     collection compares those values with the default comparer, which calls
    ///     <c>CompareTo</c> of each value at the first read of the view.
    /// </summary>
    public static bool SortsWithTheDefaultComparer(IMethodSymbol method) =>
        ValueFromFunction.TryGetValue(
            key: LoopStateEvaluator.OperatorName(method),
            value: out ImmutableHashSet<string>? parameters)
        && parameters.Contains("selector")
        && method.Parameters.Any(static parameter => parameter.Name == "selector")
        && method.Parameters.All(static parameter => parameter.Name != "sortComparer");

    /// <summary>
    ///     False for an argument of an operator in
    ///     <see cref="ValueFromFunction" /> that does not get the function that
    ///     computes the value. True for an argument with no parameter.
    /// </summary>
    public static bool ComputesValue(IMethodSymbol method, IParameterSymbol? parameter) =>
        parameter == null
        || (ValueFromFunction.TryGetValue(
                key: LoopStateEvaluator.OperatorName(method),
                value: out ImmutableHashSet<string>? parameters)
            && parameters.Contains(parameter.Name));

    /// <summary>
    ///     True for a parameter that gets a cell of sort orders. A view sorts by
    ///     the order that the cell holds, and runs the function of that order at
    ///     the first read of the view.
    /// </summary>
    public static bool IsOrderCell(SodaFlowSymbols symbols, IParameterSymbol? parameter) =>
        parameter?.Type is INamedTypeSymbol cell
        && symbols.IsCellOrBehaviorType(cell)
        && cell.TypeArguments.FirstOrDefault() is INamedTypeSymbol { Name: "KeyOrder" } order
        && symbols.IsSodaFlow(order);

    /// <summary>
    ///     True when a library method runs, in the call, the function that it
    ///     gets for the given parameter.
    /// </summary>
    public static bool RunsFunction(IMethodSymbol method, IParameterSymbol? parameter) =>
        RunsInTheCall.TryGetValue(
            key: LoopStateEvaluator.OperatorName(method),
            value: out ImmutableHashSet<string>? named)
        && (named.IsEmpty || (parameter != null && named.Contains(parameter.Name)));

    /// <summary>
    ///     The rule for a library method, by its name and the type of its
    ///     receiver.
    /// </summary>
    public static OperatorRule Rule(SodaFlowSymbols symbols, IMethodSymbol method, ITypeSymbol? receiverType)
    {
        string name = LoopStateEvaluator.OperatorName(method);
        bool lazy = symbols.IsLazySampleType(receiverType);
        bool stream = symbols.IsStreamType(receiverType);

        // The rows for the operators of a stream apply to a stream. A method of a different type
        // can have the same name, as the Filter of a collection view has. That method gets the
        // default rule.
        bool ofStreams = stream || symbols.IsStreamType(method.ReturnType);

        return name switch
        {
            "Run" or "RunVoid" or "WithCaptures" or "WithoutCaptures" => OperatorRule.RunsNow,
            "Value" when method.ContainingType.Name == "Operational" => OperatorRule.Updates,
            "Sample" or "Value" or "CanExecute" => OperatorRule.Read,
            "SampleLazy" => OperatorRule.SampleLazy,
            "Map" when lazy => OperatorRule.MapLazy,
            "Map" or "Choose" when stream => OperatorRule.MapStream,
            "Map" => OperatorRule.MapValue,
            "Lift" when lazy => OperatorRule.LiftLazy,
            "Calm" or "Widen" when stream => OperatorRule.StreamFromReceiver,
            "Lift" => OperatorRule.LiftValue,
            "Calm" or "AsCell" or "AsBehavior" or "AsStream" or "Widen" => OperatorRule.SameValues,
            "AsStreamSink" => OperatorRule.Receiver,
            "Apply" => OperatorRule.Combine,
            "SwitchC" or "SwitchB" => OperatorRule.SwitchValue,
            "SwitchS" => OperatorRule.SwitchStream,
            "Hold" when ofStreams => OperatorRule.Hold,
            "HoldLazy" or "AccumLazy" or "CollectLazy" when ofStreams => OperatorRule.HoldLazy,
            "ConstantLazy" => OperatorRule.ConstantLazy,
            "Constant" or "CreateSink" or "CreateStreamSink" => OperatorRule.Content,
            "Accum" or "Collect" when ofStreams => OperatorRule.Fold,
            "Updates" or "Values" => OperatorRule.Updates,
            "MapTo" when ofStreams => OperatorRule.MapTo,
            // The output of SnapshotLatest listens to the updates of each cell, thus it cannot close a
            // loop.
            "SnapshotLatest" when ofStreams => OperatorRule.SnapshotLatest,
            "Snapshot" when ofStreams => OperatorRule.Snapshot,
            "Gate" or "Filter" or "FilterSome" or "Once" when ofStreams =>
                OperatorRule.StreamFromReceiver,
            "Merge" or "OrElse" when ofStreams => OperatorRule.MergeStreams,
            // The selector runs after the block: at rank zero of the transaction of the call, and at
            // each new collection of the cell. Thus, the two are in FunctionsAfterTheCall also.
            "MergeStreams" or "OrElseStreams" => OperatorRule.MergeItemStreams,
            "Defer" when method.ContainingType.Name == "LazySample" => OperatorRule.DeferLazy,
            "Defer" or "Split" or "Debounce" when ofStreams => OperatorRule.Later,
            "Fold" or "FoldByIdentity" or "LeftJoin" or "MapStates" or "UnorderedFold" or "UnorderedFoldByIdentity" or "Union" =>
                OperatorRule.FoldCollection,
            "CreateBindableAction" => OperatorRule.BindableAction,
            "Create" when method.ContainingType.Name == "ReactiveCollection" => OperatorRule.CollectionCreate,
            "Update" or "FromUpdates" when method.ContainingType.Name == "CollectionEdit" =>
                OperatorRule.CollectionUpdate,
            "Defer" or "Split" or "At" or "Post" or "Listen" or "ListenOn" or "ListenOnce" or "ListenOnceAsync" or "Send" or "Loop" =>
                OperatorRule.Break,
            _ => OperatorRule.Default
        };
    }
}
