using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace SodaFlow.Analyzers;

/// <summary>What the analyzer knows about one expression in a loop region.</summary>
/// <remarks>
///     A class and not a struct. A state holds the state of the values it
///     contains: a cell of cells, a cell of streams, or a hold of an object.
/// </remarks>
internal sealed class LoopState
{
    private static readonly ImmutableArray<MadeObject> NoObjects = ImmutableArray<MadeObject>.Empty;

    // The most levels of objects in objects that a state keeps. A loop can put the object of a
    // turn in the object of the next turn, as a linked list does. Without a limit, each read of the
    // loop adds a level, the shape does not repeat, and the walk does not stop.
    private const int MaxObjectDepth = 8;

    private static readonly ImmutableArray<(ITypeSymbol? Type, LoopState State)> NoFaults =
        ImmutableArray<(ITypeSymbol? Type, LoopState State)>.Empty;

    public static readonly LoopState None = new(
        pending: false,
        linked: false,
        members: null,
        content: null,
        origin: null,
        functions: ImmutableArray<FunctionValue>.Empty,
        queries: ImmutableArray<QueryValue>.Empty,
        isContainer: false,
        objects: NoObjects,
        held: NoObjects);

    public static readonly LoopState PendingPlaceholder = new(
        pending: true,
        linked: true,
        members: null,
        content: null,
        origin: null,
        functions: ImmutableArray<FunctionValue>.Empty,
        queries: ImmutableArray<QueryValue>.Empty,
        isContainer: false,
        objects: NoObjects,
        held: NoObjects);

    public static readonly LoopState StreamPlaceholder = new(
        pending: false,
        linked: true,
        members: null,
        content: null,
        origin: null,
        functions: ImmutableArray<FunctionValue>.Empty,
        queries: ImmutableArray<QueryValue>.Empty,
        isContainer: false,
        objects: NoObjects,
        held: NoObjects);

    private readonly LoopState? content;

    private readonly ImmutableArray<ISymbol> readBack;

    private readonly ImmutableArray<ComputedValue> computed;

    private readonly ImmutableArray<(ITypeSymbol? Type, LoopState State)> faults;

    // A state does not change, thus it keeps each result below after the first read. Two parts of a state can be one
    // state, as two objects that take one object are. Without these, each read walks that part one time for each path to
    // it, or makes a copy of it for each path. The cost of objects that take each other then grows as a power of their
    // number. The walk of one block has its states for itself, but for the three static ones. Two threads can each make
    // a result of a static state, and each writes an equal one.
    private LoopState? bare;
    private LoopState? summary;
    private LoopState? afterTheClose;
    private LoopState? forASecondRead;
    private LoopState?[]? within;

    // The states of From, by origin. A state with no parts does not keep them. Thus, a static state holds no symbol of a
    // compilation.
    private Dictionary<ISymbol, LoopState>? fromOrigin;

    public LoopState(bool pending, bool linked, bool contentPending, bool contentLinked)
        : this(
            pending: pending,
            linked: linked,
            members: null,
            content: contentPending || contentLinked
                ? new LoopState(
                    pending: contentPending,
                    linked: contentLinked,
                    members: null,
                    content: null,
                    origin: null,
                    functions: ImmutableArray<FunctionValue>.Empty,
                    queries: ImmutableArray<QueryValue>.Empty,
                    isContainer: false,
                    objects: NoObjects,
                    held: NoObjects)
                : null,
            origin: null,
            functions: ImmutableArray<FunctionValue>.Empty,
            queries: ImmutableArray<QueryValue>.Empty,
            isContainer: false,
            objects: NoObjects,
            held: NoObjects)
    {
    }

    private LoopState(
        bool pending,
        bool linked,
        Construction? members,
        LoopState? content,
        ISymbol? origin,
        ImmutableArray<FunctionValue> functions,
        ImmutableArray<QueryValue> queries,
        bool isContainer,
        ImmutableArray<MadeObject> objects,
        ImmutableArray<MadeObject> held,
        ImmutableArray<ISymbol> readBack = default,
        ImmutableArray<ComputedValue> computed = default,
        ImmutableArray<(ITypeSymbol? Type, LoopState State)> faults = default)
    {
        // The levels below the limit become one summary. Thus, the next read gives the same state.
        if (members is { Depth: > MaxObjectDepth })
        {
            members = members.Select(static state => state.Within(MaxObjectDepth - 1));
        }

        this.faults = faults.IsDefault ? NoFaults : faults;
        this.Objects = objects;
        this.Held = held;
        this.readBack = readBack.IsDefault ? ImmutableArray<ISymbol>.Empty : readBack;
        this.computed = computed.IsDefault ? ImmutableArray<ComputedValue>.Empty : computed;
        this.Pending = pending;
        this.Linked = linked;
        this.Members = members;
        this.content = content;
        this.Origin = origin;
        this.Functions = functions;
        this.Queries = queries;
        this.IsContainer = isContainer && members != null;

        this.HasOrigin =
            !(this.IsNone && objects.IsEmpty)
            && (origin != null
                || content is { HasOrigin: true }
                || members is { HasOrigin: true }
                || (!this.faults.IsEmpty && this.faults.Any(static fault => fault.State.HasOrigin)));
    }

    /// <summary>
    ///     True when <see cref="WithOrigins(Func{ISymbol?, ISymbol?})" /> can
    ///     change an origin of this state or of a part of it. A state with no more
    ///     than an origin keeps that origin in each change, thus it counts as a
    ///     state with none.
    /// </summary>
    public bool HasOrigin { get; }

    // This state with no origin in it. All the states that differ only in their origins share it.
    private LoopState Bare => this.HasOrigin ? this.bare ??= this.WithOrigins(static _ => null) : this;

    private bool HasNoParts => this.Members == null && this.content == null && this.faults.IsEmpty;

    /// <summary>
    ///     The initial value of the expression reads the placeholder's current
    ///     value. A read of it before the close throws.
    /// </summary>
    public bool Pending { get; }

    /// <summary>
    ///     The number of levels of objects in this value: 0 for a value with no
    ///     members, and 1 for an object whose members have none.
    /// </summary>
    public int Depth => this.Members?.Depth ?? 0;

    /// <summary>Counts this state and the states of its members and of its content.</summary>
    /// <param name="measure">The count.</param>
    /// <param name="level">The level of this state: 1 for the state of a location.</param>
    public void CountIn(ref StateMeasure measure, int level)
    {
        if (!measure.Count(level: level))
        {
            return;
        }

        this.Members?.CountIn(measure: ref measure, level: level + 1);
        this.content?.CountIn(measure: ref measure, level: level + 1);
    }

    /// <summary>
    ///     The graph node of the expression is reachable from the placeholder
    ///     through links. A close with such a value is a dependency cycle.
    /// </summary>
    public bool Linked { get; }

    /// <summary>
    ///     The members of the object this expression names, when its construction
    ///     was followed. Null for a value with no members of its own.
    /// </summary>
    public Construction? Members { get; }

    /// <summary>
    ///     The name through which the value came into the code that the analyzer
    ///     reads now. It is a parameter of that code, or a member of its object.
    ///     Null in the block itself. The caller reports a read in a callee at the
    ///     call, and the origin says which argument of the call the read is about.
    /// </summary>
    public ISymbol? Origin { get; }

    /// <summary>
    ///     The functions that the expression can be, when it is a delegate: a
    ///     lambda, a local function, or a method of this compilation. A call of
    ///     the delegate runs them.
    /// </summary>
    public ImmutableArray<FunctionValue> Functions { get; }

    /// <summary>
    ///     The queries that the expression can be, or can contain. Each one runs
    ///     code of this compilation when something enumerates it, and not when the
    ///     code makes it.
    /// </summary>
    public ImmutableArray<QueryValue> Queries { get; }

    /// <summary>
    ///     True when the value contains the objects that have the members, and is
    ///     not one of them. A list, an array, and a query are such values. The
    ///     type of an expression usually tells a list from one of its elements,
    ///     but the type <c>object</c> does not.
    /// </summary>
    public bool IsContainer { get; }

    /// <summary>
    ///     The members of the object of a forward reference that this value
    ///     reads back through the reference. These members give the value its
    ///     links and its pending initial value. Only <see cref="Linked" /> and
    ///     <see cref="Pending" /> give them a meaning.
    /// </summary>
    public ImmutableArray<ISymbol> ReadBack => this.readBack;

    /// <summary>
    ///     The functions that calculate the value of this cell, or of a cell that
    ///     it reads, at the first read. They run at that read and not where the
    ///     code makes the cell.
    /// </summary>
    public ImmutableArray<ComputedValue> Computed => this.computed;

    /// <summary>
    ///     For a task, each object that its function threw, with the type that
    ///     the throw names. An await of the task, and <c>GetResult</c> of its
    ///     awaiter, throw each of them again. Empty for each other value.
    /// </summary>
    public ImmutableArray<(ITypeSymbol? Type, LoopState State)> Faults => this.faults;

    /// <summary>The same state, for a task that also holds the given objects.</summary>
    public LoopState WithFaults(ImmutableArray<(ITypeSymbol? Type, LoopState State)> more) =>
        more.IsEmpty
            ? this
            : new LoopState(
                pending: this.Pending,
                linked: this.Linked,
                members: this.Members,
                content: this.content,
                origin: this.Origin,
                functions: this.Functions,
                queries: this.Queries,
                isContainer: this.IsContainer,
                objects: this.Objects,
                held: this.Held,
                readBack: this.readBack,
                computed: this.computed,
                faults: Union(first: this.faults, second: more));

    /// <summary>The same state, for a value that holds no object of a task.</summary>
    public LoopState WithoutFaults =>
        this.faults.IsEmpty
            ? this
            : new LoopState(
                pending: this.Pending,
                linked: this.Linked,
                members: this.Members,
                content: this.content,
                origin: this.Origin,
                functions: this.Functions,
                queries: this.Queries,
                isContainer: this.IsContainer,
                objects: this.Objects,
                held: this.Held,
                readBack: this.readBack,
                computed: this.computed);

    /// <summary>
    ///     The origin of the value, or of one part of it that has an origin. A
    ///     report about a read of a part of an argument uses it.
    /// </summary>
    public ISymbol? AnyOrigin => this.Origin ?? this.content?.AnyOrigin ?? this.Members?.AnyOrigin;

    /// <summary>
    ///     The objects of <see cref="ObjectStore" /> that the value can be. Empty
    ///     for a value that the walk did not see made, and for a struct, which is
    ///     a copy at each assignment.
    /// </summary>
    public ImmutableArray<MadeObject> Objects { get; }

    /// <summary>
    ///     For a collection, the objects of <see cref="ObjectStore" /> that it
    ///     holds. An element of the collection is one of them.
    /// </summary>
    private ImmutableArray<MadeObject> Held { get; }

    /// <summary>
    ///     The same state, for a value that is no object of the store and holds
    ///     none. A tuple and a pair are such values: their parts keep the objects.
    /// </summary>
    public LoopState WithNoObjects =>
        this.Objects.IsEmpty && this.Held.IsEmpty
            ? this
            : new LoopState(
                pending: this.Pending,
                linked: this.Linked,
                members: this.Members,
                content: this.content,
                origin: this.Origin,
                functions: this.Functions,
                queries: this.Queries,
                isContainer: this.IsContainer,
                objects: NoObjects,
                held: NoObjects,
                readBack: this.readBack,
                computed: this.computed,
                faults: this.faults);

    /// <summary>
    ///     A number for what this state says. Two states that say the same have
    ///     the same number. The walk of a loop reads the loop again while a read
    ///     changes this number for a location.
    /// </summary>
    // Zero is for a shape that no code read. A shape of zero makes the number again at each read.
    public int Shape => field != 0 ? field : field = this.MakeShape();

    private int MakeShape()
    {
        unchecked
        {
            int shape = (this.Pending ? 1 : 0) | (this.Linked ? 2 : 0) | (this.IsContainer ? 4 : 0);

            shape = (shape * 397) ^ (this.content?.Shape ?? 0);
            shape = (shape * 397) ^ (this.Members?.Shape ?? 0);

            // Sum of the platform throws when a sum is too large for its type. These sums must not.
            // Each read of a loop adds the object of its turn to a location that is older than
            // the turn. Those objects have one number, and the sum has each number one time.
            shape = this.Objects.Select(static made => made.Shape)
                .Distinct()
                .Aggregate(seed: shape, func: static (sum, made) => sum + made * 31);

            shape = this.Held.Select(static made => made.Shape)
                .Distinct()
                .Aggregate(seed: shape, func: static (sum, made) => sum + made * 37);

            // Each read of a loop makes the function of each lambda again, and the query of
            // each call. The sum has each declaration and each call one time, as for the objects.
            shape = this.Functions.Select(static function => function.Declaration.SpanStart)
                .Distinct()
                .Aggregate(seed: shape, func: static (sum, start) => sum + start * 41);

            shape += this.Queries.Select(static query => query.Call.SpanStart).Distinct().Count() * 43;

            // Each read of a loop makes a new cell at each build in the loop. The sum has each
            // build one time, as for the objects.
            shape = this.computed.Select(static cell => cell.Build.SpanStart)
                .Distinct()
                .Aggregate(seed: shape, func: static (sum, build) => sum + build * 53);

            return shape + this.readBack.Length * 47 + this.faults.Length * 59;
        }
    }

    /// <summary>
    ///     True for a state with members that holds no object. For a collection,
    ///     the members are then of a value that no object of the store is.
    /// </summary>
    public bool HasMembersOfNoObject => this.Members != null && this.Held.IsEmpty;

    /// <summary>
    ///     True for a value with members that is no object of the store. Only a
    ///     copy of this state has those members.
    /// </summary>
    public bool IsOfNoObject => this.Members != null && this.Objects.IsEmpty;

    /// <summary>True for a value that holds an object of the store, as a collection does.</summary>
    public bool HoldsAnObject => !this.Held.IsEmpty;

    /// <summary>
    ///     The one object that a collection holds, of those that an element of
    ///     the given type can be. Null when it holds two or more. Null also when
    ///     the one is no new object of the store, or is an object of a turn
    ///     before. A collection holds the objects of a collection that went in
    ///     also, and those are not its elements.
    /// </summary>
    public MadeObject? TheOneNewObjectOf(ITypeSymbol? element)
    {
        ImmutableArray<MadeObject> ofThatType = this.Held.RemoveAll(made => !made.CanBe(element));
        MadeObject? only = ofThatType.Length == 1 ? ofThatType[0] : null;

        return only is { IsNew: true, IsOfTurnsBefore: false } ? only : null;
    }

    /// <summary>
    ///     The same state, for a collection that got a value. It holds each object
    ///     that the value can be. When the value is a collection whose elements
    ///     went in, it holds what that collection holds.
    /// </summary>
    public LoopState HoldingWhatCameWith(LoopState value) =>
        this.Holding(Union(first: value.Objects, second: value.Held));

    /// <summary>
    ///     The same state, for a collection that also holds an object that the
    ///     store does not know.
    /// </summary>
    public LoopState HoldingAnUnknownObject => this.Holding(ImmutableArray.Create(MadeObject.Unknown));

    /// <summary>
    ///     The same state, for a value that can be an object that the store does
    ///     not know also.
    /// </summary>
    public LoopState OrAnUnknownObject =>
        this.Objects.Contains(MadeObject.Unknown) ? this : this.WithObjects(this.Objects.Add(MadeObject.Unknown));

    /// <summary>The same state, for a collection that also holds the given objects.</summary>
    public LoopState Holding(ImmutableArray<MadeObject> more) =>
        new(
            pending: this.Pending,
            linked: this.Linked,
            members: this.Members,
            content: this.content,
            origin: this.Origin,
            functions: this.Functions,
            queries: this.Queries,
            isContainer: this.IsContainer,
            objects: this.Objects,
            held: Union(first: this.Held, second: more),
            readBack: this.readBack,
            computed: this.computed,
            faults: this.faults);

    /// <summary>The same state, for a value that is one of the given objects.</summary>
    public LoopState WithObjects(ImmutableArray<MadeObject> objects) =>
        new(
            pending: this.Pending,
            linked: this.Linked,
            members: this.Members,
            content: this.content,
            origin: this.Origin,
            functions: this.Functions,
            queries: this.Queries,
            isContainer: this.IsContainer,
            objects: objects,
            held: this.Held,
            readBack: this.readBack,
            computed: this.computed,
            faults: this.faults);

    /// <summary>
    ///     The state of a name of an object, with the state that the store has
    ///     for the object.
    /// </summary>
    /// <param name="stored">The state of the store.</param>
    /// <param name="all">
    ///     True for a name whose objects the store has, each of them. It gets the
    ///     members of the store, which have each change to those objects. Each
    ///     other value keeps its own members also.
    /// </param>
    public LoopState RefreshedFrom(LoopState stored, bool all) =>
        new(
            pending: this.Pending || stored.Pending,
            linked: this.Linked || stored.Linked,
            members: all
                ? stored.Members ?? this.Members
                : Construction.Merge(first: this.Members, second: stored.Members),
            content: this.content == null
                ? stored.content
                : stored.content == null
                    ? this.content
                    : this.content.Join(stored.content),
            origin: this.Origin,
            functions: this.Functions.AddRange(stored.Functions.Where(function => !this.Functions.Contains(function))),
            queries: this.Queries.AddRange(stored.Queries.Where(query => !this.Queries.Contains(query))),
            isContainer: stored.Members != null ? stored.IsContainer : this.IsContainer,
            objects: this.Objects,
            held: Union(first: this.Held, second: stored.Held),
            readBack: Union(first: this.readBack, second: stored.readBack),
            computed: Union(first: this.computed, second: stored.computed),
            faults: Union(first: this.faults, second: stored.faults));

    // A value can be one of two, where only one is an object of the store. The value can then be
    // an object that the store does not know. A pair from a dictionary is such an object.
    private static ImmutableArray<MadeObject> AnUnknownObject(LoopState first, LoopState second) =>
        first.Objects.IsEmpty != second.Objects.IsEmpty
        && (first.Objects.IsEmpty ? first : second) is { Members: not null } or { Pending: true }
            ? ImmutableArray.Create(MadeObject.Unknown)
            : NoObjects;

    // The objects of the first array, and then each object of the second one that the first one
    // does not have. A block that makes many objects has long arrays here. A search of the first
    // array for each object of the second one then takes the square of that number. Thus, a long
    // array gets a set for the search.
    private static ImmutableArray<MadeObject> Union(ImmutableArray<MadeObject> first, ImmutableArray<MadeObject> second)
    {
        if (second.IsEmpty || first == second)
        {
            return first;
        }

        if (first.IsEmpty)
        {
            return second;
        }

        if (first.Length < SearchWithASetFrom)
        {
            return first.AddRange(second.Where(made => !first.Contains(made)));
        }

        HashSet<MadeObject> has = [.. first];

        return first.AddRange(second.Where(made => !has.Contains(made)));
    }

    // The length of an array of objects from which a set is faster than a search of the array.
    private const int SearchWithASetFrom = 16;

    private static ImmutableArray<ComputedValue> Union(
        ImmutableArray<ComputedValue> first,
        ImmutableArray<ComputedValue> second) =>
        second.IsEmpty || first == second
            ? first
            : first.IsEmpty
                ? second
                : first.AddRange(second.Where(cell => !first.Contains(cell)));

    private static ImmutableArray<(ITypeSymbol? Type, LoopState State)> Union(
        ImmutableArray<(ITypeSymbol? Type, LoopState State)> first,
        ImmutableArray<(ITypeSymbol? Type, LoopState State)> second) =>
        second.IsEmpty || first == second
            ? first
            : first.IsEmpty
                ? second
                : first.AddRange(
                    second.Where(fault => !first.Any(known =>
                        ReferenceEquals(objA: known.State, objB: fault.State)
                        && SymbolEqualityComparer.Default.Equals(x: known.Type, y: fault.Type))));

    private static ImmutableArray<ISymbol> Union(ImmutableArray<ISymbol> first, ImmutableArray<ISymbol> second) =>
        second.IsEmpty || first == second
            ? first
            : first.IsEmpty
                ? second
                : first.AddRange(
                    second.Where(member => !first.Contains(value: member, comparer: SymbolEqualityComparer.Default)));

    /// <summary>
    ///     The state of a member of the object of a forward reference, which the
    ///     code reads back through the reference. The close gives the member its
    ///     value. Thus, the member itself gives the member its links and its
    ///     initial value.
    /// </summary>
    public static LoopState ReadBackOf(ISymbol member) =>
        new(
            pending: true,
            linked: true,
            members: null,
            content: null,
            origin: null,
            functions: ImmutableArray<FunctionValue>.Empty,
            queries: ImmutableArray<QueryValue>.Empty,
            isContainer: false,
            objects: NoObjects,
            held: NoObjects,
            readBack: ImmutableArray.Create(member));

    /// <summary>The same state, which also reads back the given members.</summary>
    public LoopState ReadingBack(ImmutableArray<ISymbol> members) =>
        members.IsEmpty || members == this.readBack
            ? this
            : new LoopState(
                pending: this.Pending,
                linked: this.Linked,
                members: this.Members,
                content: this.content,
                origin: this.Origin,
                functions: this.Functions,
                queries: this.Queries,
                isContainer: this.IsContainer,
                objects: this.Objects,
                held: this.Held,
                readBack: Union(first: this.readBack, second: members),
                computed: this.computed,
                faults: this.faults);

    /// <summary>The state of a value that this expression holds.</summary>
    public LoopState Content => this.content ?? None;

    public bool ContentPending => this.content?.Pending ?? false;

    public bool ContentLinked => this.content?.Linked ?? false;

    /// <summary>A container whose values have this state.</summary>
    public LoopState AsContent =>
        new(
            pending: false,
            linked: false,
            members: null,
            content: this.IsNone ? null : this,
            origin: this.Origin,
            functions: ImmutableArray<FunctionValue>.Empty,
            queries: ImmutableArray<QueryValue>.Empty,
            isContainer: false,
            objects: NoObjects,
            held: NoObjects);

    /// <summary>
    ///     The state of a value that the code can get only after the close, as
    ///     the value of a firing is. Nothing reads that value before the close,
    ///     thus no part of it is pending, and a query in it runs after the close.
    ///     Its links stay.
    /// </summary>
    public LoopState AfterTheClose =>
        this.afterTheClose ??= this.IsNone
            ? this
            : new LoopState(
                pending: false,
                linked: this.Linked,
                members: this.Members?.Select(static state => state.AfterTheClose),
                content: this.content?.AfterTheClose,
                origin: this.Origin,
                functions: ImmutableArray<FunctionValue>.Empty,
                queries: ImmutableArray<QueryValue>.Empty,
                isContainer: this.IsContainer,
                objects: NoObjects,
                held: NoObjects,
                readBack: this.readBack);

    /// <summary>
    ///     The same state for a second read of the block. An object of the store
    ///     and the evaluator of a query are of one read. Thus, no part of the
    ///     state keeps them.
    /// </summary>
    /// <remarks>
    ///     The state keeps its functions. A function that a send gives to a sink
    ///     runs in the second read, as the function of an <c>Apply</c> or of
    ///     <c>FromUpdates</c> does. It reads the code around it as that code was
    ///     at the end of the first read.
    /// </remarks>
    public LoopState ForASecondRead =>
        this.forASecondRead ??= new LoopState(
            pending: this.Pending,
            linked: this.Linked,
            members: this.Members?.Select(static state => state.ForASecondRead),
            content: this.content?.ForASecondRead,
            origin: this.Origin,
            functions: this.Functions,
            queries: ImmutableArray<QueryValue>.Empty,
            isContainer: this.IsContainer,
            objects: NoObjects,
            held: NoObjects,
            readBack: this.readBack);

    /// <summary>True when the analyzer knows nothing about the expression.</summary>
    public bool IsNone =>
        !this.Pending
        && !this.Linked
        && this.Members == null
        && this.content == null
        && this.Functions.IsEmpty
        && this.Queries.IsEmpty
        && this.computed.IsEmpty
        && this.faults.IsEmpty;

    /// <summary>
    ///     The same state for a value that contains the objects which have the
    ///     members.
    /// </summary>
    public LoopState AsContainer => this.IsContainer || this.Members == null ? this : this.WithContainer(true);

    /// <summary>
    ///     The same state for one element of a value that contains objects. The
    ///     element can be one of the objects that have the members.
    /// </summary>
    public LoopState AsElement => this.IsContainer ? this.WithContainer(false) : this;

    /// <summary>
    ///     The state of one element of this collection. A collection with no
    ///     members has no mark of a container, and its element is one of the
    ///     objects that it holds also.
    /// </summary>
    public LoopState AsOneOfItsElements =>
        this.IsContainer || this.Held.IsEmpty ? this.AsElement : this.WithContainer(false);

    /// <summary>
    ///     The same state, for a delegate that is none of the functions of the
    ///     given declaration.
    /// </summary>
    public LoopState WithoutFunctionsOf(SyntaxNode declaration) =>
        new(
            pending: this.Pending,
            linked: this.Linked,
            members: this.Members,
            content: this.content,
            origin: this.Origin,
            functions: this.Functions.RemoveAll(function => function.Declaration == declaration),
            queries: this.Queries,
            isContainer: this.IsContainer,
            objects: this.Objects,
            held: this.Held,
            computed: this.computed);

    /// <summary>The state of a delegate that is one known function.</summary>
    public static LoopState OfFunction(FunctionValue function) =>
        new(
            pending: false,
            linked: false,
            members: null,
            content: null,
            origin: null,
            functions: ImmutableArray.Create(function),
            queries: ImmutableArray<QueryValue>.Empty,
            isContainer: false,
            objects: NoObjects,
            held: NoObjects);

    public LoopState Join(LoopState other)
    {
        if (other is { IsNone: true, Objects.IsEmpty: true, Held.IsEmpty: true })
        {
            return this;
        }

        if (this.IsNone && this.Objects.IsEmpty && this.Held.IsEmpty)
        {
            return other;
        }

        return new LoopState(
            pending: this.Pending || other.Pending,
            linked: this.Linked || other.Linked,
            members: Construction.Merge(
                first: FilledParts(known: this, other: other),
                second: FilledParts(known: other, other: this)),
            content: this.content == null
                ? other.content
                : other.content == null
                    ? this.content
                    : this.content.Join(other.content),
            origin: this.Origin ?? other.Origin,
            functions: this.Functions.IsEmpty
                ? other.Functions
                : this.Functions.AddRange(other.Functions.Where(function => !this.Functions.Contains(function))),
            queries: this.Queries.IsEmpty
                ? other.Queries
                : this.Queries.AddRange(other.Queries.Where(query => !this.Queries.Contains(query))),
            // The value is a container only when each state that has members says so. A local
            // that is a list on one path and an object on a second path can be the object.
            isContainer: this.Members == null
                ? other.IsContainer
                : other.Members == null
                    ? this.IsContainer
                    : this.IsContainer && other.IsContainer,
            objects: Union(
                first: Union(first: this.Objects, second: other.Objects),
                second: AnUnknownObject(first: this, second: other)),
            held: Union(first: this.Held, second: other.Held),
            readBack: Union(first: this.readBack, second: other.readBack),
            computed: Union(first: this.computed, second: other.computed),
            faults: Union(first: this.faults, second: other.faults));
    }

    // A part of a pair that only one of two states knows gets the state of the other one also.
    private static Construction? FilledParts(LoopState known, LoopState other) =>
        known.Members is { HasParts: true } members ? members.FillParts(other) : known.Members;

    public LoopState WithPending(bool pending) =>
        new(
            pending: pending,
            linked: this.Linked,
            members: this.Members,
            content: this.content,
            origin: this.Origin,
            functions: this.Functions,
            queries: this.Queries,
            isContainer: this.IsContainer,
            objects: this.Objects,
            held: this.Held,
            readBack: this.readBack,
            computed: this.computed,
            faults: this.faults);

    /// <summary>The same state, for a cell that also runs the given functions at its first read.</summary>
    public LoopState Computing(ImmutableArray<ComputedValue> cells) =>
        cells.IsEmpty || cells == this.computed
            ? this
            : new LoopState(
                pending: this.Pending,
                linked: this.Linked,
                members: this.Members,
                content: this.content,
                origin: this.Origin,
                functions: this.Functions,
                queries: this.Queries,
                isContainer: this.IsContainer,
                objects: this.Objects,
                held: this.Held,
                readBack: this.readBack,
                computed: Union(first: this.computed, second: cells),
                faults: this.faults);

    public LoopState WithLinked(bool linked) =>
        new(
            pending: this.Pending,
            linked: linked,
            members: this.Members,
            content: this.content,
            origin: this.Origin,
            functions: this.Functions,
            queries: this.Queries,
            isContainer: this.IsContainer,
            objects: this.Objects,
            held: this.Held,
            readBack: this.readBack,
            computed: this.computed,
            faults: this.faults);

    // The same state with no more than the given number of levels of objects. The last level is a
    // summary of the levels below it.
    private LoopState Within(int levels) =>
        this.Depth <= levels
            ? this
            : levels == 0
                ? this.Summary
                : (this.within ??= new LoopState?[MaxObjectDepth])[levels] ??= this.MakeWithin(levels);

    // Two states with one bare state give two results with one bare state also.
    private LoopState MakeWithin(int levels)
    {
        LoopState made = this.WithMembers(this.Members?.Select(state => state.Within(levels - 1)));

        if (made.HasOrigin)
        {
            made.bare = this.Bare.Within(levels);
        }

        return made;
    }

    /// <summary>
    ///     The state of a value with no members, which has what each of its
    ///     members has. A read of a member of a value with no members gives the
    ///     state of the value. Thus, the read of a member of the summary has what
    ///     the member had, and also what the other members had.
    /// </summary>
    private LoopState Summary =>
        this.summary ??= (this.Members?.Members ?? [])
        .Aggregate(
            seed: this.WithMembers(null),
            func: static (all, member) => all.Join(member.Value.Summary));

    public LoopState WithMembers(Construction? members) =>
        new(
            pending: this.Pending,
            linked: this.Linked,
            members: members,
            content: this.content,
            origin: this.Origin,
            functions: this.Functions,
            queries: this.Queries,
            isContainer: this.IsContainer,
            objects: this.Objects,
            held: this.Held,
            readBack: this.readBack,
            computed: this.computed,
            faults: this.faults);

    /// <summary>The same state for a value that is also the given query.</summary>
    public LoopState WithQuery(QueryValue query) =>
        this.Queries.Contains(query)
            ? this
            : new LoopState(
                pending: this.Pending,
                linked: this.Linked,
                members: this.Members,
                content: this.content,
                origin: this.Origin,
                functions: this.Functions,
                queries: this.Queries.Add(query),
                isContainer: this.IsContainer,
                objects: this.Objects,
                held: this.Held,
                readBack: this.readBack,
                computed: this.computed,
                faults: this.faults);

    /// <summary>A state that has only the queries of this one.</summary>
    public LoopState OnlyQueries =>
        this.Queries.IsEmpty
            ? None
            : new LoopState(
                pending: false,
                linked: false,
                members: null,
                content: null,
                origin: null,
                functions: ImmutableArray<FunctionValue>.Empty,
                queries: this.Queries,
                isContainer: false,
                objects: NoObjects,
                held: NoObjects);

    private LoopState WithContainer(bool isContainer) =>
        new(
            pending: this.Pending,
            linked: this.Linked,
            members: this.Members,
            content: this.content,
            origin: this.Origin,
            functions: this.Functions,
            queries: this.Queries,
            isContainer: isContainer,
            // A container holds the objects that the value is. An element is one of the objects
            // that its container holds.
            objects: isContainer ? NoObjects : this.Held,
            held: isContainer ? Union(first: this.Objects, second: this.Held) : NoObjects,
            readBack: this.readBack,
            computed: this.computed,
            faults: this.faults);

    public LoopState WithContent(LoopState content) =>
        new(
            pending: this.Pending,
            linked: this.Linked,
            members: this.Members,
            content: content.IsNone ? null : content,
            origin: this.Origin,
            functions: this.Functions,
            queries: this.Queries,
            isContainer: this.IsContainer,
            objects: this.Objects,
            held: this.Held,
            readBack: this.readBack,
            computed: this.computed,
            faults: this.faults);

    /// <summary>
    ///     The same state with each origin changed: the origin of the value, of
    ///     its content, and of each of its members. The function gets null for a
    ///     part with no origin.
    /// </summary>
    /// <remarks>
    ///     Two parts of a state can be one state. An object that gets the same
    ///     object in two members is an example. This method makes one new state
    ///     for each such state, and not one for each path to it. Thus, the new
    ///     state has the same parts in common as this state. Without that, each
    ///     object that the code makes from objects before it doubles the work.
    ///     States that differ only in their origins share one state with no
    ///     origin. Thus, an object that goes into a callee and comes back is the
    ///     state that went in, and it is not a copy.
    /// </remarks>
    public LoopState WithOrigins(Func<ISymbol?, ISymbol?> map) =>
        this.WithOrigins(
            map: map,
            done: this.HasNoParts
                ? null
                : new Dictionary<LoopState, LoopState>(ByReference.Instance));

    // The dictionary has the new state of each state that this change made. It is null for a state
    // with no parts, which has no state in common with a different part.
    private LoopState WithOrigins(Func<ISymbol?, ISymbol?> map, IDictionary<LoopState, LoopState>? done)
    {
        // An object of the store with no state can get a state after this, and that state then
        // has the origin of the object.
        if (this.IsNone && this.Objects.IsEmpty)
        {
            return this;
        }

        if (done != null && done.TryGetValue(key: this, value: out LoopState? made))
        {
            return made;
        }

        LoopState changed =
            new(
                pending: this.Pending,
                linked: this.Linked,
                members: this.Members?.Select(state => state.WithOrigins(map: map, done: done)),
                content: this.content?.WithOrigins(map: map, done: done),
                origin: map(this.Origin),
                functions: this.Functions,
                queries: this.Queries,
                isContainer: this.IsContainer,
                objects: this.Objects,
                held: this.Held,
                readBack: this.readBack,
                computed: this.computed,
                faults: this.faults.IsEmpty
                    ? this.faults
                    : this.faults.Select(fault => (fault.Type, fault.State.WithOrigins(map: map, done: done)))
                        .ToImmutableArray());

        if (changed.HasOrigin)
        {
            changed.bare = this.Bare;
        }
        else
        {
            changed = this.HasOrigin ? this.bare ??= changed : this;
        }

        done?[this] = changed;

        return changed;
    }

    /// <summary>
    ///     The same state, for a value that can be a second object where it can be
    ///     an object of the store. Each part of the state gets its second objects
    ///     also.
    /// </summary>
    /// <param name="second">Gives the second object. Null for an object that has none.</param>
    public LoopState WithAlso(Func<MadeObject, MadeObject?> second) =>
        this.IsNone && this.Objects.IsEmpty && this.Held.IsEmpty
            ? this
            : new LoopState(
                pending: this.Pending,
                linked: this.Linked,
                members: this.Members?.Select(state => state.WithAlso(second)),
                content: this.content?.WithAlso(second),
                origin: this.Origin,
                functions: this.Functions,
                queries: this.Queries,
                isContainer: this.IsContainer,
                objects: WithAlso(objects: this.Objects, second: second),
                held: WithAlso(objects: this.Held, second: second),
                readBack: this.readBack,
                computed: this.computed,
                faults: this.faults);

    private static ImmutableArray<MadeObject> WithAlso(
        ImmutableArray<MadeObject> objects,
        Func<MadeObject, MadeObject?> second)
    {
        ImmutableArray<MadeObject> all = objects;

        foreach (MadeObject made in objects)
        {
            if (second(made) is { } also && !all.Contains(also))
            {
                all = all.Add(also);
            }
        }

        return all;
    }

    /// <summary>The same state, with the one origin for each of its parts.</summary>
    public LoopState From(ISymbol origin)
    {
        if (this.HasNoParts)
        {
            return this.WithOrigins(_ => origin);
        }

        LoopState of = this.Bare;
        of.fromOrigin ??= new Dictionary<ISymbol, LoopState>(SymbolEqualityComparer.Default);

        if (!of.fromOrigin.TryGetValue(key: origin, value: out LoopState? made))
        {
            made = of.WithOrigins(_ => origin);
            of.fromOrigin[origin] = made;
        }

        return made;
    }

    /// <summary>The same state, with the origin for each part that has none.</summary>
    public LoopState FromIfUnknown(ISymbol? origin) =>
        origin == null
            ? this
            : this.HasOrigin
                ? this.WithOrigins(known => known ?? origin)
                : this.From(origin);

    // Compares two states by reference. Two states that say the same are still two parts for
    // WithOrigins, and a state does not change after the code makes it.
    private sealed class ByReference : IEqualityComparer<LoopState>
    {
        public static ByReference Instance { get; } = new();

        public bool Equals(LoopState? x, LoopState? y) => ReferenceEquals(objA: x, objB: y);

        public int GetHashCode(LoopState obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
