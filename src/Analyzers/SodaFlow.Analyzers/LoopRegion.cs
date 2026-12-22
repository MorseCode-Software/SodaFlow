using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SodaFlow.Analyzers;

/// <summary>
///     The code that runs while one loop is open, which is the body of a loop
///     block.
/// </summary>
internal sealed class LoopRegion(
    in Compilation compilation,
    in SodaFlowSymbols symbols,
    in ISymbol placeholder,
    in LoopState placeholderState,
    in SyntaxNode root,
    in Action<Diagnostic> report,
    in CancellationToken cancellation,
    in Action<(int Size, int Height)>? readsALoopAgain,
    in LoopRegion? readBefore)
{
    // The walk reads at most this many callee bodies for one block. A block that needs more is
    // code that calls itself through many paths, and the limit is what ends the work.
    private const int MaxFrames = 512;

    // The largest states that a read of a loop can leave for one more read. SinkWalker reads a loop
    // again while a read gives a location a new state. A loop can put the object of a turn in a
    // cell or in a stream that the object of the next turn holds. The limit of levels in LoopState
    // does not count that level. Thus, each read adds a level, and the reads do not stop. Each read
    // also takes longer than the read before, thus MaxReadsOfALoop does not stop them soon. A loop
    // that puts the object of a turn in many members of the next object has the same cost.
    //
    // Thus, the walk does not read a loop again after a read that left more states or more levels
    // than these numbers. StateMeasure counts them. The walk keeps the states of the reads before.
    // They are states that the turns of the loop can give, thus a report from them is correct. A
    // later read can find a report that the walk then misses.
    //
    // No other loop of SodaFlow.Analyzers.Tests gets to either number. The largest that they leave
    // is 3,999 states, from a loop that MaxReadsOfALoop stops, and 9 levels. LoopConvergenceTests
    // reads a loop up to the height on a stack of 256 KB.
    internal const int MaxSizeOfWhatALoopLeaves = 4096;

    internal const int MaxHeightOfWhatALoopLeaves = 64;

    private readonly CancellationToken cancellation = cancellation;
    private readonly Action<(int Size, int Height)>? readsALoopAgain = readsALoopAgain;
    private readonly Compilation compilation = compilation;

    // The fields that the code sets while the loop is open, where the walk does not know the
    // object. Such a field is a static field, or a field of an object that the block did not
    // make.
    private readonly Dictionary<ISymbol, LoopState> fields = new(SymbolEqualityComparer.Default);

    // For each key of the fields: the number of the writes to a member at the last state that it got.
    private readonly Dictionary<ISymbol, int> lastWrites = new(SymbolEqualityComparer.Default);

    // For each member: each write through a name that gave the field its state. The record has the
    // name, the objects of the store that the owner can be, and the number of the write.
    private readonly Dictionary<ISymbol, List<NamedWrite>> writesThroughNames =
        new(SymbolEqualityComparer.Default);

    // Each two names that an assignment made two names of one value, from Links.
    private readonly List<NameLink> links = [];

    // For a field that holds an array: each put into an element through a local that got the array,
    // with the constant index or -1. See PutsThroughLocalsOf.
    private readonly Dictionary<ISymbol, List<(int Index, LoopState Held)>> putsThroughLocals =
        new(SymbolEqualityComparer.Default);

    // Each two fields that an assignment gave one list or one array, from LinksTwoFields.
    private readonly List<(ISymbol One, ISymbol Other)> linkedFields = [];

    // For a static field that holds an array: each put into an element through the field at a constant index. A
    // put at one index does not change a different element. See PutsAtAnIndexOf.
    private readonly Dictionary<ISymbol, List<(int Index, LoopState Held)>> putsAtIndexes =
        new(SymbolEqualityComparer.Default);

    // The fields that the code set through an owner whose object the walk knows, with that owner for each write. A read
    // through a different owner does not get such a write. See SetFieldOfAnOwner.
    private readonly Dictionary<ISymbol, List<(object Owner, LoopState State)>> ownedFields =
        new(SymbolEqualityComparer.Default);

    // The static members of a generic type that the code set through a type whose type arguments have no type
    // parameter. Each such type has its own location. A write through a type with an open type argument goes to the
    // fields, and each read of the member gets it. See ClosedKeyOf.
    private readonly Dictionary<ISymbol, LoopState> closedFields = new(SymbolEqualityComparer.Default);

    // True when a key of the fields is a property of an interface: see FieldState.
    private bool hasInterfaceFields;

    // The results of calls whose callee the walk read, and which no creation gave.
    private readonly HashSet<MadeObject> olderObjects = [];
    private readonly Dictionary<SyntaxTree, SemanticModel> models = [];
    private readonly Dictionary<ISymbol, ExpressionSyntax?> initializerOf = new(SymbolEqualityComparer.Default);

    private readonly Dictionary<ISymbol, ImmutableArray<ISymbol>> namedByTheInitializer =
        new(SymbolEqualityComparer.Default);

    private readonly Action<Diagnostic> report = report;

    // A read of the block after the first one reports only what the reads before did not.
    private readonly HashSet<(string Id, Location Location)> reported = readBefore?.reported ?? [];

    // The reads of a run in the branch of a condition whose value the walk does not know. Each read of
    // the block adds to them. The last read reports each one whose location has no other report: see
    // ReportTheUndecidedReads.
    private readonly Dictionary<Location, Diagnostic> undecided = readBefore?.undecided ?? [];

    // The walk and the evaluator get the symbol and the type of one node many times. The compiler
    // computes them again at each call, thus the region keeps them.
    private readonly Dictionary<ExpressionSyntax, Conversion> conversionOf = [];
    private readonly Dictionary<SyntaxNode, ISymbol?> symbolOf = [];
    private readonly Dictionary<ExpressionSyntax, ITypeSymbol?> typeOf = [];

    // The compiler makes a new array of the declarations of a local each time. The walk takes a loop
    // shape before and after each function that runs for each element, and each shape tests each local.
    private readonly Dictionary<ISymbol, ImmutableArray<SyntaxReference>> declarationsOf =
        new(SymbolEqualityComparer.Default);

    private int frames;
    private int objectFrames;

    // The members of the object of a forward reference that the code samples at the end of the
    // transaction, before a switch links to them.
    private readonly HashSet<ISymbol> forced = new(SymbolEqualityComparer.Default);
    private readonly HashSet<INamedTypeSymbol> startedTypes = new(SymbolEqualityComparer.Default);

    // The types whose static constructor the walk reads now. A use of such a type in its own static constructor
    // runs it no second time.
    private readonly HashSet<INamedTypeSymbol> startingTypes = new(SymbolEqualityComparer.Default);

    // True for a type declaration that has a static initializer. Each name in its code asks.
    private readonly Dictionary<TypeDeclarationSyntax, bool> hasStaticInitializers = [];

    // The lambdas and the local functions that the walk reads for a call now.
    private readonly HashSet<SyntaxNode> activeFunctions = [];

    // The bodies of the loops that the walk reads now, from the first read of each one to its last
    // read. See ReadsALoopIn.
    private readonly List<SyntaxNode> loopsThatTheWalkReads = [];

    // The callee bodies that the walk reads now, from the first call. A body that the walk reads
    // in a read of the same body has the shape of its call also.
    private readonly List<(SyntaxNode Body, int? Shape)> walks = [];

    // The key is a lambda or a local function that the walk read for a call. The value has the
    // locals and the parameters that a function in it reads or writes.
    private readonly Dictionary<SyntaxNode, ImmutableHashSet<ISymbol>?> captured = [];

    /// <summary>The one state of each object that the code of the region makes.</summary>
    public ObjectStore Objects { get; } = new();

    /// <summary>The content that the sends of the read before gave to the sinks.</summary>
    public SentContent SentBefore { get; } = readBefore?.Sent ?? new SentContent();

    /// <summary>The content that the sends of this read give to the sinks.</summary>
    public SentContent Sent { get; } = new();

    /// <summary>
    ///     The field behind each property that the walk asked about, or null
    ///     for a property with no such field. The evaluator reads the
    ///     declaration of a property one time.
    /// </summary>
    public Dictionary<ISymbol, IFieldSymbol?> FieldsBehind { get; } = new(SymbolEqualityComparer.Default);

    // The functions that run after the transaction of the block, while the walk reads them.
    private readonly HashSet<SyntaxNode> readAfterTheTransaction = [];

    /// <summary>
    ///     True while the walk reads a function that runs after the transaction
    ///     of the block. A send in that function gives content to the sink after
    ///     the close.
    /// </summary>
    public bool ReadsCodeAfterTheTransaction => this.readAfterTheTransaction.Count > 0;

    /// <summary>
    ///     True after the walk read a continuation whose task keeps its
    ///     findings. Only then can a wait of a task report findings.
    /// </summary>
    public bool KeepsTheReadsOfAContinuation { get; set; }

    /// <summary>Reads a function that runs after the transaction of the block.</summary>
    /// <remarks>
    ///     A posted function can post a function also. The walk does not read a
    ///     function again while it reads that function. Thus, a function that
    ///     posts itself does not make the walk continue without end.
    /// </remarks>
    /// <param name="function">The declaration of the function.</param>
    /// <param name="read">The read of the function.</param>
    public void ReadAfterTheTransaction(SyntaxNode function, Action read)
    {
        if (!this.readAfterTheTransaction.Add(function))
        {
            return;
        }

        try
        {
            read();
        }
        finally
        {
            this.readAfterTheTransaction.Remove(function);
        }
    }

    /// <summary>
    ///     For each local that holds an object, true when no code can give a
    ///     field of that object a different object. See
    ///     KeepsTheObjectsOfItsFields.
    /// </summary>
    public Dictionary<ISymbol, bool> HoldersOfFields { get; } = new(SymbolEqualityComparer.Default);

    /// <summary>
    ///     For each object of the store that is the result of a call of a
    ///     helper that the walk did not read, that call. See
    ///     LoopStateEvaluator.IsWrittenThroughASecondResult.
    /// </summary>
    public Dictionary<MadeObject, InvocationExpressionSyntax> UnreadResults { get; } = [];

    /// <summary>
    ///     Each write to a member through the result of a call of such a
    ///     helper, or through a local of one. Each has the call, the member,
    ///     and the count of member writes of the region at the write.
    /// </summary>
    public List<(InvocationExpressionSyntax Call, ISymbol Member, int At)> WritesThroughResults { get; } = [];

    /// <summary>
    ///     For each record of the members of this in code on an object of the
    ///     store, where that record began. See
    ///     LoopStateEvaluator.WrittenThroughASecondNameOfThis.
    /// </summary>
    public ConditionalWeakTable<Dictionary<ISymbol, LoopState>, LoopStateEvaluator.StartOfARecord> StartsOfRecords
    {
        get;
    } = new();

    /// <summary>
    ///     For each local collection, true when the walk knows which value
    ///     went in at each index. See KeepsItsIndexes.
    /// </summary>
    public Dictionary<ISymbol, bool> KeepsItsIndexes { get; } = new(SymbolEqualityComparer.Default);

    /// <summary>The body of the block.</summary>
    public SyntaxNode Root { get; } = root;

    /// <summary>The assemblies of the library, as this compilation sees them.</summary>
    public SodaFlowSymbols Symbols { get; } = symbols;

    public ISymbol Placeholder { get; } = placeholder;

    public LoopState PlaceholderState { get; } = placeholderState;

    /// <summary>
    ///     True for the block of a forward reference, whose placeholder holds the
    ///     object that the block returns.
    /// </summary>
    public bool ReadsBack => !this.PlaceholderState.Content.ReadBack.IsEmpty;

    /// <summary>
    ///     Records the members of the object of a forward reference that the code
    ///     samples at the end of the transaction.
    /// </summary>
    public void Forces(ImmutableArray<ISymbol> members) => this.forced.UnionWith(members);

    public string PlaceholderName => this.Placeholder.Name;

    /// <summary>The assembly that the block is in.</summary>
    public IAssemblySymbol Assembly => this.compilation.Assembly;

    /// <summary>
    ///     The type of the platform with the metadata name. Null when the
    ///     compilation has no such type.
    /// </summary>
    /// <param name="name">The metadata name, such as <c>System.Exception</c>.</param>
    public INamedTypeSymbol? TypeOfThePlatform(string name) => this.compilation.GetTypeByMetadataName(name);

    /// <summary>True when the code set a field to a value with a state.</summary>
    public bool HasFields =>
        this.fields.Count > 0
        || this.closedFields.Count > 0
        || this.putsAtIndexes.Count > 0
        || this.ownedFields.Count > 0;

    /// <summary>
    ///     True when the code set a field through an owner that the walk knows:
    ///     see <see cref="SetFieldOfAnOwner" />.
    /// </summary>
    public bool HasOwnedFields => this.ownedFields.Count > 0;

    /// <summary>
    ///     True when the code put a value into an element of the array of a
    ///     static field: see <see cref="AddAPutAtAnIndex" />.
    /// </summary>
    public bool HasPutsAtIndexes => this.putsAtIndexes.Count > 0;

    /// <summary>
    ///     Records that the walk reads the static constructor of a type. False
    ///     when a use that is sure to run read it before, or when the walk reads
    ///     it now. Call <see cref="EndsTheStaticConstructorOf" /> after the read.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="sure">
    ///     True when the use always runs. Only such a use runs the constructor
    ///     for each use after it.
    /// </param>
    public bool StartsTheType(INamedTypeSymbol type, bool sure)
    {
        if (this.startedTypes.Contains(type) || !this.startingTypes.Add(type))
        {
            return false;
        }

        if (sure)
        {
            this.startedTypes.Add(type);
        }

        return true;
    }

    /// <summary>Records the end of the read of the static constructor of a type.</summary>
    public void EndsTheStaticConstructorOf(INamedTypeSymbol type) => this.startingTypes.Remove(type);

    /// <summary>
    ///     True when a type declaration has an initializer of a static field or
    ///     of a static property. Each part of a partial type counts.
    /// </summary>
    public bool HasStaticInitializers(TypeDeclarationSyntax type)
    {
        if (!this.hasStaticInitializers.TryGetValue(key: type, value: out bool has))
        {
            // A read in one part of a type runs the initializers of the type. Only a partial type
            // needs the compiler to find its other parts.
            has = type.Modifiers.Any(SyntaxKind.PartialKeyword)
                  && this.ModelFor(type).GetDeclaredSymbol(type) is { } declared
                ? declared.DeclaringSyntaxReferences.Any(static reference =>
                    reference.GetSyntax() is TypeDeclarationSyntax part && DeclaresStaticInitializers(part))
                : DeclaresStaticInitializers(type);

            this.hasStaticInitializers[type] = has;
        }

        return has;
    }

    private static bool DeclaresStaticInitializers(TypeDeclarationSyntax type) =>
        type.Members.Any(static member =>
            member.Modifiers.Any(SyntaxKind.StaticKeyword)
            && member switch
            {
                FieldDeclarationSyntax field => field.Declaration.Variables.Any(static one => one.Initializer != null),
                PropertyDeclarationSyntax property => property.Initializer != null,
                _ => false
            });

    /// <summary>
    ///     Keeps the objects as results of calls that a second call can give
    ///     also. See <see cref="IsAnOlderObject" />.
    /// </summary>
    public void NotesOlderObjects(ImmutableArray<MadeObject> objects) => this.olderObjects.UnionWith(objects);

    /// <summary>
    ///     True for the result of a call whose callee the walk read and which no
    ///     creation in that callee gave.
    /// </summary>
    public bool IsAnOlderObject(MadeObject one) => this.olderObjects.Contains(one);

    /// <summary>A number for what the fields say, from <see cref="LoopState.Shape" />.</summary>
    public int ShapeOfFields =>
        unchecked(
            this.fields.Aggregate(
                seed: 0,
                func: static (sum, one) => unchecked(
                    sum + ShapeNumber.Of(location: ShapeNumber.Of(one.Key.Name), state: one.Value.Shape)))
            + this.putsAtIndexes.Aggregate(
                seed: 0,
                func: static (sum, one) => unchecked(
                    sum
                    + one.Value.Aggregate(
                        seed: ShapeNumber.Of(one.Key.Name),
                        func: static (all, put) => unchecked(
                            all + ShapeNumber.Of(location: put.Index + 1, state: put.Held.Shape)))))
            + this.closedFields.Aggregate(
                seed: 0,
                func: static (sum, one) => unchecked(
                    sum
                    + ShapeNumber.Of(
                        location: SymbolEqualityComparer.Default.GetHashCode(one.Key),
                        state: one.Value.Shape)))
            + this.ownedFields.Aggregate(
                seed: 0,
                func: static (sum, one) => unchecked(
                    sum
                    + one.Value.Aggregate(
                        seed: ShapeNumber.Of(one.Key.Name) * 7,
                        func: static (all, write) => unchecked(all + write.State.Shape)))));

    /// <summary>
    ///     Counts each state that <see cref="ShapeOfFields" /> reads. See
    ///     <see cref="LoopState.CountIn" />.
    /// </summary>
    /// <param name="measure">The count.</param>
    public void CountFieldsIn(ref StateMeasure measure)
    {
        foreach (KeyValuePair<ISymbol, LoopState> field in this.fields)
        {
            field.Value.CountIn(measure: ref measure, level: 1);
        }

        foreach (KeyValuePair<ISymbol, List<(int Index, LoopState Held)>> puts in this.putsAtIndexes)
        {
            foreach ((int _, LoopState held) in puts.Value)
            {
                held.CountIn(measure: ref measure, level: 1);
            }
        }

        foreach (KeyValuePair<ISymbol, LoopState> field in this.closedFields)
        {
            field.Value.CountIn(measure: ref measure, level: 1);
        }

        foreach (KeyValuePair<ISymbol, List<(object Owner, LoopState State)>> writes in this.ownedFields)
        {
            foreach ((object _, LoopState state) in writes.Value)
            {
                state.CountIn(measure: ref measure, level: 1);
            }
        }
    }

    /// <summary>
    ///     The state of a field that the code set while the loop is open. The
    ///     field is the origin of that state, in each frame that reads it.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <param name="canHave">
    ///     False for a key that the object of the read cannot have. See
    ///     <see cref="Construction.StateWithTheAliases" /> and
    ///     <see cref="Construction.StateImplementedTogether" />.
    /// </param>
    /// <param name="owner">
    ///     The owner of the read, from <see cref="SetFieldOfAnOwner" />, or null
    ///     when the walk does not know it. A read through a known owner does not
    ///     get a write through a different known owner.
    /// </param>
    public LoopState FieldState(ISymbol field, Func<ISymbol, bool>? canHave = null, object? owner = null)
    {
        LoopState own = this.OwnFieldState(states: this.fields, field: field, canHave: canHave);
        ImmutableArray<ISymbol> named = this.FieldsNamedByTheInitializerOf(field);

        if (this.ownedFields.Count > 0)
        {
            own = own.Join(this.OwnFieldState(states: this.OwnedFieldsFor(owner), field: field, canHave: canHave));
        }

        if (this.closedFields.Count > 0)
        {
            own = own.Join(this.ClosedFieldState(field));
        }

        return named.IsEmpty ? own : this.WithTheFieldsNamed(state: own, named: named, canHave: canHave);
    }

    // The state of a static member from the writes through a closed type. A read through a closed type gets the writes
    // through that type. Each other read gets the writes through each closed type.
    private LoopState ClosedFieldState(ISymbol field)
    {
        if (ClosedKeyOf(field) is { } closed)
        {
            return this.closedFields.TryGetValue(key: closed, value: out LoopState? state)
                ? state.From(closed)
                : LoopState.None;
        }

        ISymbol definition = field.OriginalDefinition;

        return this.closedFields
            .Where(one => SymbolEqualityComparer.Default.Equals(x: one.Key.OriginalDefinition, y: definition))
            .Aggregate(seed: LoopState.None, func: static (all, one) => all.Join(one.Value.From(one.Key)));
    }

    /// <summary>
    ///     The member itself, for a static member of a generic type whose type
    ///     arguments have no type parameter. Null for each other member.
    /// </summary>
    /// <remarks>
    ///     Each closed type of a generic type has its own static members. A type
    ///     parameter can be each type. Thus, a member through an open type has
    ///     the key of its definition, as each other member has.
    /// </remarks>
    public static ISymbol? ClosedKeyOf(ISymbol member) =>
        member is { IsStatic: true, ContainingType: { } type }
        && !SymbolEqualityComparer.Default.Equals(x: member, y: member.OriginalDefinition)
        && IsClosed(type)
            ? member
            : null;

    // True for a type with no type parameter in it, also in the type that contains it.
    private static bool IsClosed(ITypeSymbol type) =>
        type switch
        {
            ITypeParameterSymbol or IErrorTypeSymbol => false,
            IArrayTypeSymbol array => IsClosed(array.ElementType),
            IPointerTypeSymbol pointer => IsClosed(pointer.PointedAtType),
            INamedTypeSymbol named => named.TypeArguments.All(IsClosed)
                                      && (named.ContainingType == null || IsClosed(named.ContainingType)),
            _ => true
        };

    // The state of each field from the writes through an owner that can be the owner of a read. Null is each owner.
    private Dictionary<ISymbol, LoopState> OwnedFieldsFor(object? owner)
    {
        Dictionary<ISymbol, LoopState> visible = new(SymbolEqualityComparer.Default);

        foreach (KeyValuePair<ISymbol, List<(object Owner, LoopState State)>> field in this.ownedFields)
        {
            foreach ((object writer, LoopState state) in field.Value)
            {
                if (owner == null || owner.Equals(writer))
                {
                    visible[field.Key] =
                        visible.TryGetValue(key: field.Key, value: out LoopState? before) ? before.Join(state) : state;
                }
            }
        }

        return visible;
    }

    // Most fields have no named field. Thus, only this method makes the function that it gives Aggregate.
    private LoopState WithTheFieldsNamed(
        LoopState state,
        ImmutableArray<ISymbol> named,
        Func<ISymbol, bool>? canHave) =>
        named.Aggregate(
            seed: state,
            func: (all, one) => all.Join(this.OwnFieldState(states: this.fields, field: one, canHave: canHave)));

    private LoopState OwnFieldState(
        IReadOnlyDictionary<ISymbol, LoopState> states,
        ISymbol field,
        Func<ISymbol, bool>? canHave) =>
        Construction.StateWithTheAliases(
                states: states,
                key: field.OriginalDefinition,
                stateOf: static (key, state) => state.From(key),
                canHave: canHave)
            .Join(
                Construction.StateImplementedTogether(
                    states: states,
                    key: field.OriginalDefinition,
                    stateOf: static (key, state) => state.From(key),
                    implementations: this.Symbols.Implementations,
                    hasInterfaceMembers: this.hasInterfaceFields,
                    canHave: canHave));

    /// <summary>
    ///     A copy of the state of each static field now, for
    ///     <see cref="JoinsTheFieldsOf" />.
    /// </summary>
    public (Dictionary<ISymbol, LoopState> Fields, Dictionary<ISymbol, LoopState> Closed) TheFieldsNow() =>
        (new Dictionary<ISymbol, LoopState>(dictionary: this.fields, comparer: SymbolEqualityComparer.Default),
            new Dictionary<ISymbol, LoopState>(
                dictionary: this.closedFields,
                comparer: SymbolEqualityComparer.Default));

    /// <summary>
    ///     Gives each static field also the state that it had at an earlier time,
    ///     from <see cref="TheFieldsNow" />.
    /// </summary>
    /// <param name="earlier">The copy of that time.</param>
    public void JoinsTheFieldsOf((Dictionary<ISymbol, LoopState> Fields, Dictionary<ISymbol, LoopState> Closed) earlier)
    {
        Join(now: this.fields, before: earlier.Fields);
        Join(now: this.closedFields, before: earlier.Closed);

        return;

        static void Join(IDictionary<ISymbol, LoopState> now, IEnumerable<KeyValuePair<ISymbol, LoopState>> before)
        {
            foreach (KeyValuePair<ISymbol, LoopState> pair in before)
            {
                now[pair.Key] =
                    now.TryGetValue(key: pair.Key, value: out LoopState? state) ? state.Join(pair.Value) : pair.Value;
            }
        }
    }

    /// <summary>
    ///     Records a value that the code gives to a field. The walk does not know
    ///     which object has the field, thus each object of the type has that state
    ///     to the end of the block.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <param name="state">The state of the value.</param>
    /// <param name="replaces">
    ///     True for a field with one location, such as a static field, and a
    ///     write that always runs. The value then replaces the value before it.
    /// </param>
    public void SetField(ISymbol field, LoopState state, bool replaces)
    {
        if (ClosedKeyOf(field) is { } closed)
        {
            this.SetAClosedField(field: closed, state: state, replaces: replaces);

            return;
        }

        ISymbol key = field.OriginalDefinition;

        // A state that only holds objects of the store says what the owner of the field holds.
        if (state is { IsNone: true, HoldsAnObject: false })
        {
            if (replaces)
            {
                this.fields.Remove(key);
            }

            return;
        }

        this.fields[key] =
            !replaces && this.fields.TryGetValue(key: key, value: out LoopState? existing)
                ? existing.Join(state)
                : state;

        this.lastWrites[key] = this.MemberWrites;

        // A second field that holds the same array gets each put into it also. A read of this field reads that
        // field too, thus the two directions are the same.
        foreach (ISymbol named in this.FieldsNamedByTheInitializerOf(key))
        {
            this.fields[named] =
                this.fields.TryGetValue(key: named, value: out LoopState? before) ? before.Join(state) : state;

            this.lastWrites[named] = this.MemberWrites;
        }

        this.hasInterfaceFields |= key is IPropertySymbol { ContainingType.TypeKind: TypeKind.Interface };
    }

    // The same as SetField, for a member of a closed type. The last write has the key of the definition, as a read of
    // LastWriteOf has it.
    private void SetAClosedField(ISymbol field, LoopState state, bool replaces)
    {
        if (state is { IsNone: true, HoldsAnObject: false })
        {
            if (replaces)
            {
                this.closedFields.Remove(field);
            }

            return;
        }

        this.closedFields[field] =
            !replaces && this.closedFields.TryGetValue(key: field, value: out LoopState? existing)
                ? existing.Join(state)
                : state;

        this.lastWrites[field.OriginalDefinition] = this.MemberWrites;
    }

    /// <summary>
    ///     Records a value that the code gives to a member of one owner that the
    ///     walk knows. Other names of that object can have no record of the
    ///     write. A read through a different known owner does not get it, and each
    ///     other read does, as for <see cref="SetField" />.
    /// </summary>
    /// <param name="field">The member.</param>
    /// <param name="state">The state of the value.</param>
    /// <param name="owner">
    ///     The owner: an object of the store, or a <see cref="StaticOwner" />. Two
    ///     owners that are not equal are two different objects.
    /// </param>
    public void SetFieldOfAnOwner(ISymbol field, LoopState state, object owner)
    {
        ISymbol key = field.OriginalDefinition;

        if (state is { IsNone: true, HoldsAnObject: false })
        {
            return;
        }

        if (!this.ownedFields.TryGetValue(key: key, value: out List<(object Owner, LoopState State)>? writes))
        {
            writes = [];
            this.ownedFields[key] = writes;
        }

        writes.Add((owner, state));
        this.lastWrites[key] = this.MemberWrites;
        this.hasInterfaceFields |= key is IPropertySymbol { ContainingType.TypeKind: TypeKind.Interface };
    }

    /// <summary>
    ///     The static fields with readonly that hold the same object as a static
    ///     field with readonly, from its initializer. That is the field that the
    ///     initializer names, the field that the initializer of that field names,
    ///     and so on. Empty for each other field.
    /// </summary>
    /// <remarks>
    ///     No code can give such a field a different value after its
    ///     initializer. Thus, the two fields hold one object at each read.
    /// </remarks>
    private ImmutableArray<ISymbol> FieldsNamedByTheInitializerOf(ISymbol field)
    {
        if (field.OriginalDefinition is not IFieldSymbol { IsStatic: true, IsReadOnly: true } original)
        {
            return ImmutableArray<ISymbol>.Empty;
        }

        field = original;

        if (this.namedByTheInitializer.TryGetValue(key: field, value: out ImmutableArray<ISymbol> known))
        {
            return known;
        }

        List<ISymbol> named = [];

        for (ISymbol at = field; named.Count < 8;)
        {
            if (this.InitializerOf(at) is not ((IdentifierNameSyntax or MemberAccessExpressionSyntax) and var value)
                || this.ModelFor(value).GetSymbolInfo(value).Symbol?.OriginalDefinition
                    is not IFieldSymbol { IsStatic: true, IsReadOnly: true } next
                || SymbolEqualityComparer.Default.Equals(x: next, y: field)
                || named.Contains(value: next, comparer: SymbolEqualityComparer.Default))
            {
                break;
            }

            named.Add(next);
            at = next;
        }

        ImmutableArray<ISymbol> all = named.ToImmutableArray();
        this.namedByTheInitializer[field] = all;

        return all;
    }

    private SemanticModel ModelFor(SyntaxTree tree)
    {
        if (!this.models.TryGetValue(key: tree, value: out SemanticModel? model))
        {
            model = this.compilation.GetSemanticModel(tree);
            this.models[tree] = model;
        }

        return model;
    }

    public SemanticModel ModelFor(SyntaxNode node) => this.ModelFor(node.SyntaxTree);

    /// <summary>
    ///     The initializer of a field or of a property, when no code can give the
    ///     member a different value after it. Null for each other member.
    /// </summary>
    /// <remarks>
    ///     The member is a field with readonly, or a property with only a getter
    ///     that has no body. Only a constructor of the type can give such a
    ///     member a value. Thus, a constructor that has the name of the member in
    ///     its code can give it a different value.
    /// </remarks>
    public ExpressionSyntax? InitializerOf(ISymbol member)
    {
        if (!this.initializerOf.TryGetValue(key: member, value: out ExpressionSyntax? found))
        {
            found = FindTheInitializerOf(member);
            this.initializerOf[member] = found;
        }

        return found;
    }

    private static ExpressionSyntax? FindTheInitializerOf(ISymbol member)
    {
        ExpressionSyntax? value =
            member.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() switch
            {
                VariableDeclaratorSyntax { Initializer.Value: { } ofAField } => ofAField,
                PropertyDeclarationSyntax { Initializer.Value: { } ofAProperty, AccessorList: { } accessors }
                    when accessors.Accessors.All(static accessor =>
                        accessor is { Body: null, ExpressionBody: null }) => ofAProperty,
                _ => null
            };

        if (value == null)
        {
            return null;
        }

        bool aConstructorNamesIt =
            member.ContainingType.DeclaringSyntaxReferences
                .SelectMany(static declared => declared.GetSyntax().ChildNodes())
                .OfType<ConstructorDeclarationSyntax>()
                .Where(constructor => constructor.Modifiers.Any(SyntaxKind.StaticKeyword) == member.IsStatic)
                .Any(constructor => constructor.DescendantTokens()
                    .Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == member.Name));

        return aConstructorNamesIt ? null : value;
    }

    /// <summary>The symbol that a node names, or null when it names none.</summary>
    public ISymbol? SymbolOf(SyntaxNode node)
    {
        if (!this.symbolOf.TryGetValue(key: node, value: out ISymbol? symbol))
        {
            symbol = this.ModelFor(node).GetSymbolInfo(node).Symbol;
            this.symbolOf[node] = symbol;
        }

        return symbol;
    }

    /// <summary>
    ///     True for a local that the given code declares. The region keeps the
    ///     declarations of each local.
    /// </summary>
    /// <param name="local">The local.</param>
    /// <param name="code">The body of a loop, or a function.</param>
    public bool IsDeclaredIn(ISymbol local, SyntaxNode code)
    {
        if (!this.declarationsOf.TryGetValue(key: local, value: out ImmutableArray<SyntaxReference> declarations))
        {
            declarations = local.DeclaringSyntaxReferences;
            this.declarationsOf[local] = declarations;
        }

        return LoopStateEvaluator.IsDeclaredIn(declarations: declarations, code: code);
    }

    /// <summary>
    ///     The operator that makes the conversion which the compiler adds to an
    ///     expression. Null when it adds none, or one that no operator makes.
    /// </summary>
    public IMethodSymbol? ConversionOf(ExpressionSyntax expression) =>
        this.ConversionAt(expression) is { IsUserDefined: true, MethodSymbol: { } method } ? method : null;

    /// <summary>
    ///     True when the compiler converts the value of the expression, a tuple
    ///     that is not a tuple literal, to a different tuple type. Each element
    ///     then gets a conversion that no node shows. A nullable conversion can
    ///     contain such a conversion, and the caller looks at the types.
    /// </summary>
    public bool ConvertsATuple(ExpressionSyntax expression) =>
        this.ConversionAt(expression) is { IsTupleConversion: true } or { IsNullable: true };

    /// <summary>
    ///     True when the compiler converts the value of the expression, of the
    ///     type dynamic, with a conversion that the binder finds at run time.
    /// </summary>
    public bool ConvertsADynamic(ExpressionSyntax expression) => this.ConversionAt(expression).IsDynamic;

    private Conversion ConversionAt(ExpressionSyntax expression)
    {
        if (!this.conversionOf.TryGetValue(key: expression, value: out Conversion conversion))
        {
            conversion = this.ModelFor(expression).GetConversion(expression);
            this.conversionOf[expression] = conversion;
        }

        return conversion;
    }

    /// <summary>
    ///     The operator of the code that converts a value of the type to bool
    ///     with no cast. Null when no such operator makes that conversion.
    /// </summary>
    public IMethodSymbol? ConversionToBoolean(ITypeSymbol from) =>
        this.compilation.ClassifyConversion(
                source: from,
                destination: this.compilation.GetSpecialType(SpecialType.System_Boolean))
            is { IsImplicit: true, IsUserDefined: true, MethodSymbol: { } method }
            ? method
            : null;

    /// <summary>
    ///     The operator of the code that converts a value of the first type to
    ///     the second one. Null when no such operator makes that conversion.
    /// </summary>
    public IMethodSymbol? ConversionOperator(ITypeSymbol from, ITypeSymbol to) =>
        this.compilation.ClassifyConversion(source: from, destination: to).MethodSymbol;

    /// <summary>
    ///     True when a value of the first type can be a value of the second
    ///     type, also through a cast. No operator of the code converts it.
    /// </summary>
    public bool CanBe(ITypeSymbol from, ITypeSymbol to) =>
        this.compilation.ClassifyConversion(source: from, destination: to) is { Exists: true, IsUserDefined: false };

    /// <summary>
    ///     True when the compiler converts the first type to the second one with
    ///     no cast. No operator converts an interface. Thus, each value of a first
    ///     type that is an interface is then a value of the second type.
    /// </summary>
    public bool Converts(ITypeSymbol from, ITypeSymbol to) =>
        this.compilation.ClassifyConversion(source: from, destination: to).IsImplicit;

    /// <summary>
    ///     The type of an expression. A collection expression has no type of its
    ///     own, and has the type that the compiler converts it to. A conditional
    ///     or a switch expression whose results are such expressions is the same.
    /// </summary>
    public ITypeSymbol? TypeOf(ExpressionSyntax expression)
    {
        if (!this.typeOf.TryGetValue(key: expression, value: out ITypeSymbol? type))
        {
            TypeInfo info = this.ModelFor(expression).GetTypeInfo(expression);

            type =
                info.Type == null
                && expression
                    is CollectionExpressionSyntax
                    or ConditionalExpressionSyntax
                    or SwitchExpressionSyntax
                    or ParenthesizedExpressionSyntax
                    ? info.ConvertedType
                    : info.Type;

            this.typeOf[expression] = type;
        }

        return type;
    }

    /// <summary>
    ///     Reports a diagnostic one time. The walk can read the same lambda or
    ///     local function from more than one call.
    /// </summary>
    private void Report(Diagnostic diagnostic)
    {
        if (this.reported.Add((diagnostic.Id, diagnostic.Location)))
        {
            this.report(diagnostic);
        }
    }

    // A read of such a run becomes an SF1007 at the location of its report.
    // A value that goes to unseen code from such a run gets no report.
    private void Report(Finding finding)
    {
        if (!finding.Undecided)
        {
            this.Report(finding.Diagnostic);

            return;
        }

        if (!finding.Escape)
        {
            Location location = finding.Diagnostic.Location;

            this.undecided[location] =
                Diagnostic.Create(
                    descriptor: Diagnostics.UndecidedRun,
                    location: location,
                    location.SourceTree?.GetText().ToString(location.SourceSpan) ?? string.Empty,
                    this.PlaceholderName);
        }
    }

    // A report at the location of the same read wins. The walk can find a warning there in a read of
    // the block after this one, thus only the last read reports.
    private void ReportTheUndecidedReads()
    {
        foreach (Diagnostic diagnostic in this.undecided.Values
                     .Where(diagnostic => this.reported.All(reported => reported.Location != diagnostic.Location))
                     .ToList())
        {
            this.Report(diagnostic);
        }
    }

    /// <summary>
    ///     True while the walk tests a run of the timers or a Dispose in a
    ///     callee. The test then counts each condition whose value the walk does
    ///     not know as true.
    /// </summary>
    public bool CountsAnUndecidedCondition { get; set; }

    /// <summary>
    ///     Counts one more callee body that the walk reads. False when the block
    ///     is at its limit, and the callee is then code that the analyzer does not
    ///     read.
    /// </summary>
    public bool TryEnter() => ++this.frames <= MaxFrames;

    /// <summary>
    ///     True when the walk can read a loop again, after a read that left
    ///     the given states. See <see cref="MaxSizeOfWhatALoopLeaves" />.
    /// </summary>
    /// <param name="left">
    ///     The result of <see cref="LoopStateEvaluator.MeasureOfWhatALoopLeaves" />
    ///     after the read.
    /// </param>
    public bool CanReadALoopAgain(StateMeasure left)
    {
        if (left.IsOver)
        {
            return false;
        }

        this.readsALoopAgain?.Invoke((left.Size, left.Height));

        return true;
    }

    /// <summary>
    ///     Ends the analysis of the block when the compiler canceled it. An editor
    ///     cancels an analysis at each change to the file. The compiler stops
    ///     between two blocks, and only this call stops the walk of one block.
    /// </summary>
    public void StopWhenCanceled() => this.cancellation.ThrowIfCancellationRequested();

    /// <summary>
    ///     The number of writes to a member of an object that the walk read in
    ///     this region. A member can have a new value after each of them.
    /// </summary>
    public int MemberWrites { get; private set; }

    /// <summary>Records a write to a member of an object.</summary>
    public void AddAMemberWrite() => this.MemberWrites++;

    /// <summary>
    ///     Records a write to a member through a name, when the write gave the
    ///     field its state now. See <see cref="WritesThroughNamesOf" />.
    /// </summary>
    /// <param name="member">The member.</param>
    /// <param name="name">
    ///     The name of the owner, or null when the walk cannot read it again.
    ///     Such a write can be through each name.
    /// </param>
    /// <param name="objects">The objects of the store that the owner can be.</param>
    /// <param name="canBeAnUnknownObject">See <see cref="NamedWrite.CanBeAnUnknownObject" />.</param>
    public void NotesAWriteThroughAName(
        ISymbol member,
        NameKey? name,
        ImmutableArray<MadeObject> objects,
        bool canBeAnUnknownObject)
    {
        ISymbol key = member.OriginalDefinition;

        if (this.LastWriteOf(key) != this.MemberWrites)
        {
            return;
        }

        if (!this.writesThroughNames.TryGetValue(key: key, value: out List<NamedWrite>? writes))
        {
            writes = [];
            this.writesThroughNames[key] = writes;
        }

        writes.Add(
            new NamedWrite(
                name: name,
                objects: objects,
                at: this.MemberWrites,
                canBeAnUnknownObject: canBeAnUnknownObject));
    }

    /// <summary>
    ///     Each write to a member through a name that went to the field, from
    ///     <see cref="NotesAWriteThroughAName" />.
    /// </summary>
    public IReadOnlyList<NamedWrite> WritesThroughNamesOf(ISymbol member) =>
        this.writesThroughNames.TryGetValue(key: member.OriginalDefinition, value: out List<NamedWrite>? writes)
            ? writes
            : [];

    /// <summary>Records that an assignment made two names of one value.</summary>
    public void Links(NameLink link) => this.links.Add(link);

    /// <summary>
    ///     Takes away each link of a name that gets a different value. An element
    ///     or a field of a name that gets a different value is in a different
    ///     object then.
    /// </summary>
    public void TakesAwayTheLinksOf(NameKey name)
    {
        if (this.links.Count > 0)
        {
            this.links.RemoveAll(link => link.One.IsIn(name) || link.Other.IsIn(name));
        }
    }

    /// <summary>Each link from <see cref="Links" /> that the record has now.</summary>
    public IReadOnlyList<NameLink> AllLinks => this.links;

    /// <summary>
    ///     Records a put into an element of the array of a field, through a local
    ///     that got the array.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <param name="index">The constant index, or -1.</param>
    /// <param name="held">The state of the array with the value in it.</param>
    public void AddAPutThroughALocal(ISymbol field, int index, LoopState held)
    {
        this.AddAPutThroughALocalOf(key: field.OriginalDefinition, index: index, held: held);
        this.AddAPutThroughTheFieldsLinkedTo(field: field, index: index, held: held);
    }

    private void AddAPutThroughALocalOf(ISymbol key, int index, LoopState held)
    {
        if (!this.putsThroughLocals.TryGetValue(key: key, value: out List<(int Index, LoopState Held)>? puts))
        {
            puts = [];
            this.putsThroughLocals[key] = puts;
        }

        puts.Add((index, held));
    }

    /// <summary>True when the record has a link from <see cref="LinksTwoFields" />.</summary>
    public bool HasLinkedFields => this.linkedFields.Count > 0;

    /// <summary>
    ///     Records that an assignment gave a field the list or the array of a
    ///     second field, as <c>B = A</c> does. Then, a put through one of them,
    ///     or through a local of one of them, goes into the record of each.
    /// </summary>
    /// <param name="one">The field that got the value.</param>
    /// <param name="other">The field that gave the value.</param>
    public void LinksTwoFields(ISymbol one, ISymbol other) =>
        this.linkedFields.Add((one.OriginalDefinition, other.OriginalDefinition));

    /// <summary>
    ///     Removes each link of a field from <see cref="LinksTwoFields" />. The
    ///     field has one location, and it gets a different value.
    /// </summary>
    public void TakesAwayTheLinksOfAField(ISymbol field)
    {
        if (this.linkedFields.Count > 0)
        {
            ISymbol key = field.OriginalDefinition;

            this.linkedFields.RemoveAll(link =>
                SymbolEqualityComparer.Default.Equals(x: link.One, y: key)
                || SymbolEqualityComparer.Default.Equals(x: link.Other, y: key));
        }
    }

    /// <summary>
    ///     Records a put into the list or the array of a field for each field
    ///     that a chain of links from <see cref="LinksTwoFields" /> gives. The
    ///     field itself does not get it.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <param name="index">The constant index, or -1.</param>
    /// <param name="held">The state of the list with the value in it.</param>
    public void AddAPutThroughTheFieldsLinkedTo(ISymbol field, int index, LoopState held)
    {
        if (this.linkedFields.Count == 0)
        {
            return;
        }

        List<ISymbol> reached = [field.OriginalDefinition];

        for (int i = 0; i < reached.Count; i++)
        {
            foreach ((ISymbol one, ISymbol other) in this.linkedFields)
            {
                ISymbol? next =
                    SymbolEqualityComparer.Default.Equals(x: one, y: reached[i])
                        ? other
                        : SymbolEqualityComparer.Default.Equals(x: other, y: reached[i])
                            ? one
                            : null;

                if (next != null && !reached.Contains(value: next, comparer: SymbolEqualityComparer.Default))
                {
                    reached.Add(next);
                    this.AddAPutThroughALocalOf(key: next, index: index, held: held);
                }
            }
        }
    }

    /// <summary>
    ///     Takes away each put through a local at the given index of the array of
    ///     a field. A sure put through the field there replaces them.
    /// </summary>
    public void ReplacesThePutsThroughLocals(ISymbol field, int index)
    {
        if (this.putsThroughLocals.TryGetValue(
                key: field.OriginalDefinition,
                value: out List<(int Index, LoopState Held)>? puts))
        {
            puts.RemoveAll(put => put.Index == index);
        }
    }

    /// <summary>
    ///     The state of the array of a field from the puts through a local that
    ///     got it, from <see cref="AddAPutThroughALocal" />.
    /// </summary>
    public LoopState PutsThroughLocalsOf(ISymbol field) =>
        this.putsThroughLocals.Count > 0
        && this.putsThroughLocals.TryGetValue(
            key: field.OriginalDefinition,
            value: out List<(int Index, LoopState Held)>? puts)
            ? puts.Aggregate(seed: LoopState.None, func: static (all, put) => all.Join(put.Held))
            : LoopState.None;

    /// <summary>
    ///     Records a put into an element of the array of a static field, through
    ///     the field, at a constant index. A second field that holds the same
    ///     array gets the put also, as in <see cref="SetField" />.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <param name="index">The constant index.</param>
    /// <param name="held">The state of the array with the value in it.</param>
    public void AddAPutAtAnIndex(ISymbol field, int index, LoopState held)
    {
        ISymbol key = field.OriginalDefinition;
        this.AddAPutAtAnIndexOf(key: key, index: index, held: held);

        foreach (ISymbol named in this.FieldsNamedByTheInitializerOf(key))
        {
            this.AddAPutAtAnIndexOf(key: named, index: index, held: held);
        }
    }

    private void AddAPutAtAnIndexOf(ISymbol key, int index, LoopState held)
    {
        if (!this.putsAtIndexes.TryGetValue(key: key, value: out List<(int Index, LoopState Held)>? puts))
        {
            puts = [];
            this.putsAtIndexes[key] = puts;
        }

        puts.Add((index, held));
        this.lastWrites[key] = this.MemberWrites;
    }

    /// <summary>
    ///     The state of the array of a static field from the puts at a constant
    ///     index, from <see cref="AddAPutAtAnIndex" />. A read of one element gets
    ///     only the puts at its index. Each other read gets all of them.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <param name="index">The constant index of the element that the code reads, or null.</param>
    public LoopState PutsAtAnIndexOf(ISymbol field, int? index)
    {
        if (this.putsAtIndexes.Count == 0)
        {
            return LoopState.None;
        }

        ISymbol key = field.OriginalDefinition;

        return this.FieldsNamedByTheInitializerOf(key)
            .Aggregate(
                seed: this.PutsAtAnIndexIn(key: key, index: index),
                func: (all, named) => all.Join(this.PutsAtAnIndexIn(key: named, index: index)));
    }

    private LoopState PutsAtAnIndexIn(ISymbol key, int? index) =>
        this.putsAtIndexes.TryGetValue(key: key, value: out List<(int Index, LoopState Held)>? puts)
            ? puts.Where(put => index == null || put.Index == index)
                .Aggregate(seed: LoopState.None, func: (all, put) => all.Join(put.Held.From(key)))
            : LoopState.None;

    /// <summary>
    ///     The value of <see cref="MemberWrites" /> when a field last got a state
    ///     from <see cref="SetField" />. -1 for a field with no state.
    /// </summary>
    public int LastWriteOf(ISymbol field) =>
        this.lastWrites.TryGetValue(key: field.OriginalDefinition, value: out int at) ? at : -1;

    /// <summary>
    ///     Counts one more callee body that the walk reads only because the callee
    ///     gets an object of the store. No state from the loop goes into such a
    ///     callee. These bodies have their own limit, thus they do not use the
    ///     frames that a pending value needs.
    /// </summary>
    public bool TryEnterForObjects() => ++this.objectFrames <= MaxFrames;

    /// <summary>
    ///     Records the start of the read of a lambda or a local function for a
    ///     call. False when the walk is in a read of that function now, which is
    ///     a call of the function in its own code.
    /// </summary>
    public bool StartsACallOf(SyntaxNode function) => this.activeFunctions.Add(function);

    /// <summary>Records the end of the read that <see cref="StartsACallOf" /> started.</summary>
    public void EndsACallOf(SyntaxNode function) => this.activeFunctions.Remove(function);

    /// <summary>
    ///     Records the start of the walk of a loop, before its first read. The
    ///     walk of the loop ends after its last read.
    /// </summary>
    /// <param name="body">The body of the loop.</param>
    public void StartsTheWalkOfALoop(SyntaxNode body) => this.loopsThatTheWalkReads.Add(body);

    /// <summary>Records the end of the walk that <see cref="StartsTheWalkOfALoop" /> started.</summary>
    /// <param name="body">The body of the loop.</param>
    public void EndsTheWalkOfALoop(SyntaxNode body)
    {
        int last = this.loopsThatTheWalkReads.LastIndexOf(body);

        if (last >= 0)
        {
            this.loopsThatTheWalkReads.RemoveAt(last);
        }
    }

    /// <summary>
    ///     True when the given code has a loop that the walk reads now. A call of
    ///     that code runs in a turn of the loop. Thus, a walk of the call reads
    ///     the loop in its own turn.
    /// </summary>
    /// <remarks>
    ///     The store of objects has one record of the turn of a loop. Thus, a walk
    ///     that reads a loop in its own turn ends the turn of the first walk. The
    ///     store then has no state for an object of that turn.
    /// </remarks>
    /// <param name="code">The body of a callee.</param>
    public bool ReadsALoopIn(SyntaxNode code) =>
        this.loopsThatTheWalkReads.Exists(loop => LoopStateEvaluator.IsIn(node: loop, code: code));

    /// <summary>
    ///     True when the walk reads the given body now. A call of that body is
    ///     then a call of a method in its own code.
    /// </summary>
    public bool Walks(SyntaxNode body)
    {
        foreach ((SyntaxNode walked, int? _) in this.walks)
        {
            if (walked == body)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     True when the walk reads the given body now for a call in its own
    ///     code, and that call has the given shape.
    /// </summary>
    public bool WalksAgainWith(SyntaxNode body, int shape)
    {
        foreach ((SyntaxNode walked, int? itsShape) in this.walks)
        {
            if (walked == body && itsShape == shape)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Records the start of the read of a callee body. The shape is that of
    ///     a call in the code of the same body, and null for a different call.
    /// </summary>
    public void StartsAWalkOf(SyntaxNode body, int? shape) => this.walks.Add((body, shape));

    /// <summary>Records the end of the last read that <see cref="StartsAWalkOf" /> started.</summary>
    public void EndsAWalk() => this.walks.RemoveAt(this.walks.Count - 1);

    /// <summary>
    ///     The locals and the parameters that a function in the given function
    ///     reads or writes. Null when the compiler cannot tell.
    /// </summary>
    public ImmutableHashSet<ISymbol>? CapturedIn(SyntaxNode function)
    {
        if (!this.captured.TryGetValue(key: function, value: out ImmutableHashSet<ISymbol>? found))
        {
            SyntaxNode? body =
                function switch
                {
                    AnonymousFunctionExpressionSyntax lambda => lambda.Body,
                    LocalFunctionStatementSyntax local => local.Body ?? (SyntaxNode?)local.ExpressionBody?.Expression,
                    _ => null
                };

            DataFlowAnalysis? flow =
                body switch
                {
                    StatementSyntax statement => this.ModelFor(function).AnalyzeDataFlow(statement),
                    ExpressionSyntax expression => this.ModelFor(function).AnalyzeDataFlow(expression),
                    _ => null
                };

            found = flow is { Succeeded: true }
                ? flow.Captured.ToImmutableHashSet(SymbolEqualityComparer.Default)
                : null;

            this.captured[function] = found;
        }

        return found;
    }

    /// <summary>
    ///     Walks the region for reads that run before the close, then checks each
    ///     expression that closes the loop for a link back to the placeholder.
    /// </summary>
    /// <param name="closings">
    ///     The expressions that the block returns, or the first element of a
    ///     tuple literal that it returns.
    /// </param>
    /// <param name="withCaptures">
    ///     True for a block that returns a tuple. The first element of the tuple
    ///     closes the loop.
    /// </param>
    /// <param name="canReadAgain">True when the block can have a read after this one.</param>
    /// <returns>
    ///     False when the block needs a read after this one. A send then gave a
    ///     sink content that it did not have in this read. This read then checks
    ///     no close, because the next read gives the close more content.
    /// </returns>
    public bool Analyze(ImmutableArray<ExpressionSyntax> closings, bool withCaptures, bool canReadAgain)
    {
        LoopStateEvaluator evaluator = new(this);

        evaluator.ReadBy(
                new SinkWalker(region: this, evaluator: evaluator, sink: this.Report))
            .Visit(this.Root);

        foreach (Finding unread in evaluator.Frame.TakeUnread())
        {
            this.Report(unread);
        }

        if (canReadAgain && this.Sent.SaysMoreThan(this.SentBefore))
        {
            return false;
        }

        foreach (ExpressionSyntax closing in closings)
        {
            LoopState state = evaluator.Eval(closing);

            // A tuple that is not a literal, as from a local or a helper, can have a state for each
            // part. The state of the whole is then of each part.
            if (withCaptures
                && this.TypeOf(closing) is { IsTupleType: true }
                && state.Members?.PartsAt(ofATuple: true).ToList() is { Count: > 0 } parts)
            {
                state = parts.Where(static part => part.Position == 0)
                    .Select(static part => part.State)
                    .FirstOrDefault() ?? LoopState.None;
            }

            if (this.ReadsBack)
            {
                this.CheckReadBack(closing: closing, state: state);
            }
            else if (state.Linked)
            {
                this.Report(
                    Diagnostic.Create(
                        descriptor: Diagnostics.LinkedClose,
                        location: closing.GetLocation(),
                        this.PlaceholderName));
            }
            // The close reads the value. A function that calculates the value can read a pending value.
            else if (state.Pending || evaluator.AtTheFirstRead(read: closing, state: state, marks: null).Pending)
            {
                // A pending close with no link is a lazy sample of the loop in its own initial
                // value. That sample forces itself at the end of the transaction.
                this.Report(
                    Diagnostic.Create(
                        descriptor: Diagnostics.PendingClose,
                        location: closing.GetLocation(),
                        this.PlaceholderName));
            }
        }

        this.ReportTheUndecidedReads();

        return true;
    }

    /// <summary>
    ///     Checks the value that closes a forward reference, and each of its
    ///     members. The close gives each of them the value that the code reads
    ///     back through the reference. A value that reads back itself gets its
    ///     links or its initial value from itself.
    /// </summary>
    /// <remarks>
    ///     A cycle through two members or more needs a switch for each. The first
    ///     switch links to a value that has no link back yet, and then samples it.
    ///     A sample that is pending forces itself before the second link. Thus,
    ///     such a cycle is a link only when its values are not pending.
    /// </remarks>
    private void CheckReadBack(CSharpSyntaxNode closing, LoopState state)
    {
        Dictionary<ISymbol, LoopState> parts =
            new(SymbolEqualityComparer.Default) { [this.PlaceholderState.Content.ReadBack[0]] = state };

        foreach (KeyValuePair<ISymbol, LoopState> member in state.Members?.Members ?? [])
        {
            parts[member.Key] = member.Value;
        }

        foreach (Diagnostic diagnostic in parts
                     .Where(part => part.Value is not { Linked: false, Pending: false } && ReachesItself(part.Key))
                     .Select(part =>
                         Diagnostic.Create(
                             descriptor: IsALink(member: part.Key, value: part.Value)
                                 ? Diagnostics.LinkedClose
                                 : Diagnostics.PendingClose,
                             location: closing.GetLocation(),
                             this.PlaceholderName)))
        {
            this.Report(diagnostic);
        }

        return;

        // A sample at the end of the transaction forces the value before the switch links to it.
        bool IsALink(ISymbol member, LoopState value) =>
            value.ReadBack.Contains(value: member, comparer: SymbolEqualityComparer.Default)
                ? value.Linked && !(value.Pending && this.forced.Contains(member))
                : !value.Pending;

        bool ReachesItself(ISymbol start)
        {
            HashSet<ISymbol> seen = new(SymbolEqualityComparer.Default);
            Stack<ISymbol> next = new([start]);

            while (next.Count > 0)
            {
                if (!parts.TryGetValue(key: next.Pop(), value: out LoopState? from)
                    || from is { Linked: false, Pending: false })
                {
                    continue;
                }

                foreach (ISymbol member in from.ReadBack)
                {
                    if (SymbolEqualityComparer.Default.Equals(x: member, y: start))
                    {
                        return true;
                    }

                    if (seen.Add(member))
                    {
                        next.Push(member);
                    }
                }
            }

            return false;
        }
    }
}
