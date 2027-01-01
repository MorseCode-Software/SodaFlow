using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SodaFlow.Analyzers;

/// <summary>
///     Questions about symbols that the analyzer asks of the SodaFlow
///     assemblies. One instance is for one compilation.
/// </summary>
internal sealed class SodaFlowSymbols
{
    /// <summary>
    ///     The names of the assemblies of the library: the ones that build the
    ///     graph. With <see cref="PackagesWithNoGraph" />, these are the projects of
    ///     the solution that make a package, and a test holds the two lists to the
    ///     solution.
    /// </summary>
    /// <remarks>
    ///     A name must be equal to one in the list. An assembly of a different
    ///     owner can have a name that starts with <c>SodaFlow.</c>, and that
    ///     assembly is not the library. The analyzer follows its code, or reports
    ///     that it cannot.
    /// </remarks>
    public static readonly ImmutableHashSet<string> LibraryAssemblyNames =
        ImmutableHashSet.Create(
            equalityComparer: StringComparer.Ordinal,
            "SodaFlow",
            "SodaFlow.Async",
            "SodaFlow.Bindable.ObjectModel",
            "SodaFlow.Collections",
            "SodaFlow.Core",
            "SodaFlow.Core.Async",
            "SodaFlow.Core.Bindable.ObjectModel",
            "SodaFlow.Core.Collections",
            "SodaFlow.FSharp",
            "SodaFlow.FSharp.Async",
            "SodaFlow.FSharp.Bindable.ObjectModel",
            "SodaFlow.FSharp.Collections",
            "SodaFlow.FSharp.Testing",
            "SodaFlow.Testing");

    /// <summary>
    ///     The packages of the solution that build no graph and do not reference
    ///     one that does. <c>SodaFlow.Functional</c> has <c>Maybe</c>, <c>Either</c>,
    ///     and helpers for sequences. It runs each function in the call, as a query
    ///     of the platform does. The analyzer reads a call to it as such a call.
    /// </summary>
    public static readonly ImmutableHashSet<string> PackagesWithNoGraph =
        ImmutableHashSet.Create(equalityComparer: StringComparer.Ordinal, item: "SodaFlow.Functional");

    private static readonly ImmutableHashSet<string> PendingPlaceholderTypes =
        ImmutableHashSet.Create("LoopedCell", "LoopedBehavior");

    private static readonly ImmutableHashSet<string> StreamPlaceholderTypes =
        ImmutableHashSet.Create("LoopedStream");

    private static readonly ImmutableHashSet<string> LooperTypes =
        ImmutableHashSet.Create("CellLooper", "BehaviorLooper", "StreamLooper", "ForwardReference");

    /// <summary>
    ///     The members that read the current value of a cell, a behavior, or a
    ///     bindable built from one.
    /// </summary>
    public static readonly ImmutableHashSet<string> ReadMembers =
        ImmutableHashSet.Create("Sample", "Value", "CanExecute");

    /// <summary>
    ///     The kind of the <c>field</c> keyword of C# 14 as an expression. The
    ///     analyzer builds with a Roslyn that does not have this kind, but a host
    ///     that can parse the keyword has it. Otherwise, the value is -1.
    /// </summary>
    public static readonly int FieldKeywordKind =
        Enum.TryParse(value: "FieldExpression", result: out SyntaxKind kind) ? (int)kind : -1;

    /// <summary>
    ///     The kind of the type of an extension block of C# 14. The analyzer
    ///     builds with a Roslyn that does not have this kind, but a host that can
    ///     parse an extension block has it. Otherwise, the value is null.
    /// </summary>
    public static readonly TypeKind? ExtensionKind =
        Enum.TryParse(value: "Extension", result: out TypeKind kind) ? kind : null;

    /// <summary>
    ///     True for a property of the library that reads the current value of
    ///     its owner. The Value of an item of a map through a task is the input
    ///     that the item holds, and reads no cell.
    /// </summary>
    public bool ReadsItsOwner(IPropertySymbol property) =>
        ReadMembers.Contains(property.Name)
        && property.ContainingType.Name is not ("AsyncItem" or "AsyncQueuedItem")
        && this.IsSodaFlow(property);

    // The node actions of one compilation run at the same time, and each asks this question.
    // The methods that have a parameter whose values a callee enumerates. The walk asks at each
    // call of a method with no body to read.
    private readonly ConcurrentDictionary<IMethodSymbol, bool> takesASequence = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<IMethodSymbol, bool> takesAFunction = new(SymbolEqualityComparer.Default);

    // The constructors whose code uses this as a value, as in a put of this into a name.
    private readonly ConcurrentDictionary<IMethodSymbol, bool> givesThisAway = new(SymbolEqualityComparer.Default);

    // The fields whose object no second name can hold.
    private readonly ConcurrentDictionary<IFieldSymbol, bool> holdsItsObjectAlone = new(SymbolEqualityComparer.Default);

    // The methods whose each return gives a new object of a creation.
    private readonly ConcurrentDictionary<IMethodSymbol, bool> makesItsResult = new(SymbolEqualityComparer.Default);

    private readonly ConcurrentDictionary<IAssemblySymbol, bool> knowsTheLibrary =
        new(SymbolEqualityComparer.Default);

    private readonly ConcurrentDictionary<SyntaxTree, ImmutableHashSet<string>> definedSymbols = new();

    private readonly Lazy<bool> declaresAdd;
    private readonly Lazy<bool> declaresAwaiters;
    private readonly Lazy<bool> declaresConversions;
    private readonly Lazy<bool> declaresDeconstruct;
    private readonly Lazy<bool> declaresDispose;
    private readonly Lazy<bool> declaresDisposeAsync;
    private readonly Lazy<bool> declaresEnumerators;
    private readonly Lazy<bool> declaresAsyncEnumerators;
    private readonly Lazy<bool> declaresHandlers;
    private readonly Lazy<bool> declaresIndexers;
    private readonly Lazy<bool> declaresOperators;
    private readonly Lazy<PlatformCallbacks> declaredCallbacks;
    private readonly Lazy<bool> declaresCompare;
    private readonly Lazy<DeclaredCode> declaredCode;
    private readonly Lazy<bool> declaresPlatformMembers;
    private readonly Lazy<bool> declaresRecords;
    private readonly Lazy<bool> declaresSlice;
    private readonly Lazy<bool> declaresStaticConstructors;
    private readonly Lazy<bool> declaresToString;
    private readonly Lazy<bool> declaresTruth;
    private readonly Lazy<IMethodSymbol?> formattableToString;
    private readonly Lazy<IMethodSymbol?> asyncDisposableDisposeAsync;

    private readonly Lazy<IMethodSymbol?> spanFormattableTryFormat;
    private readonly ImmutableHashSet<IAssemblySymbol> library;

    /// <summary>
    ///     Finds the assemblies of the library in a compilation: the compilation
    ///     itself when it is one of them, and each one that it references.
    /// </summary>
    /// <param name="compilation">The compilation.</param>
    public SodaFlowSymbols(Compilation compilation)
    {
        this.library =
            compilation.SourceModule.ReferencedAssemblySymbols
                .Add(compilation.Assembly)
                .Where(static assembly => LibraryAssemblyNames.Contains(assembly.Name))
                .ToImmutableHashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);

        this.declaresAdd = Declares(compilation: compilation, name: "Add");
        this.declaresAwaiters = Declares(compilation: compilation, name: "GetAwaiter");

        this.declaresConversions =
            new Lazy<bool>(() =>
                Declares(compilation: compilation, name: "op_Implicit").Value
                || Declares(compilation: compilation, name: "op_Explicit").Value);

        this.declaresDeconstruct = Declares(compilation: compilation, name: "Deconstruct");
        this.declaresDispose = Declares(compilation: compilation, name: "Dispose");
        this.declaresDisposeAsync = Declares(compilation: compilation, name: "DisposeAsync");
        this.declaresEnumerators = Declares(compilation: compilation, name: "GetEnumerator");
        this.declaresAsyncEnumerators = Declares(compilation: compilation, name: "GetAsyncEnumerator");
        this.declaresHandlers = Declares(compilation: compilation, name: "AppendFormatted");
        this.declaresIndexers = Declares(compilation: compilation, name: "this[]");
        this.declaresSlice = Declares(compilation: compilation, name: "Slice");

        this.declaresStaticConstructors =
            Declares(compilation: compilation, name: WellKnownMemberNames.StaticConstructorName);

        this.declaresToString = Declares(compilation: compilation, name: "ToString");
        this.declaresTruth = Declares(compilation: compilation, name: "op_True");

        Lazy<bool> declaresCompareTo = Declares(compilation: compilation, name: "CompareTo");
        Lazy<bool> declaresEquals = Declares(compilation: compilation, name: "Equals");
        Lazy<bool> declaresGetHashCode = Declares(compilation: compilation, name: "GetHashCode");

        this.declaredCallbacks =
            new Lazy<PlatformCallbacks>(() =>
                (declaresCompareTo.Value ? PlatformCallbacks.Compare : PlatformCallbacks.None)
                | (declaresEquals.Value ? PlatformCallbacks.Equals : PlatformCallbacks.None)
                | (declaresGetHashCode.Value ? PlatformCallbacks.Hash : PlatformCallbacks.None)
                | (this.declaresToString.Value ? PlatformCallbacks.Text : PlatformCallbacks.None));

        // Compare of a comparer, which a collection of the platform that keeps the comparer calls.
        this.declaresCompare = Declares(compilation: compilation, name: "Compare");
        this.declaredCode = new Lazy<DeclaredCode>(() => DeclaredCode.Of(compilation));

        this.declaresPlatformMembers =
            new Lazy<bool>(() =>
                this.DeclaresEnumerators
                || this.DeclaredCallbacks != PlatformCallbacks.None
                || this.declaresCompare.Value);

        // A record has a ToString and a Deconstruct that its code does not declare. The search reads
        // the declarations of types only, and not the members.
        this.declaresRecords =
            new Lazy<bool>(() =>
                compilation.SyntaxTrees.Any(static tree =>
                    tree.GetRoot()
                        .DescendantNodes(static node =>
                            node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax)
                        .Any(static node => node is RecordDeclarationSyntax)));

        this.declaresOperators =
            new Lazy<bool>(() =>
                compilation.ContainsSymbolsWithName(
                    predicate: static name => name.StartsWith(value: "op_", comparisonType: StringComparison.Ordinal),
                    filter: SymbolFilter.Member));

        INamedTypeSymbol root = compilation.GetSpecialType(SpecialType.System_Object);

        this.ObjectToString =
            root.GetMembers("ToString")
                .OfType<IMethodSymbol>()
                .FirstOrDefault(static method => method.Parameters.IsEmpty);

        this.ObjectEquals =
            root.GetMembers("Equals")
                .OfType<IMethodSymbol>()
                .FirstOrDefault(static method => method is { IsStatic: false, Parameters.Length: 1 });

        this.ObjectGetHashCode =
            root.GetMembers("GetHashCode")
                .OfType<IMethodSymbol>()
                .FirstOrDefault(static method => method.Parameters.IsEmpty);

        this.formattableToString =
            new Lazy<IMethodSymbol?>(() =>
                compilation.GetTypeByMetadataName("System.IFormattable")
                    ?.GetMembers("ToString")
                    .OfType<IMethodSymbol>()
                    .FirstOrDefault(static method => method.Parameters.Length == 2));

        this.spanFormattableTryFormat =
            new Lazy<IMethodSymbol?>(() =>
                compilation.GetTypeByMetadataName("System.ISpanFormattable")
                    ?.GetMembers("TryFormat")
                    .OfType<IMethodSymbol>()
                    .FirstOrDefault());

        this.DisposableDispose =
            compilation.GetSpecialType(SpecialType.System_IDisposable)
                .GetMembers("Dispose")
                .OfType<IMethodSymbol>()
                .FirstOrDefault();

        this.asyncDisposableDisposeAsync =
            new Lazy<IMethodSymbol?>(() =>
                compilation.GetTypeByMetadataName("System.IAsyncDisposable")
                    ?.GetMembers("DisposeAsync")
                    .OfType<IMethodSymbol>()
                    .FirstOrDefault());

        this.Overrides = new OverrideIndex(compilation);
        this.Implementations = new ImplementationIndex(compilation);
    }

    /// <summary>The fields whose objects no code changes after the initializer.</summary>
    public UnchangedStatics Unchanged { get; } = new();

    /// <summary>
    ///     True when the compilation declares a method with the name <c>Add</c>.
    ///     A collection initializer can call it.
    /// </summary>
    /// <remarks>
    ///     Each property with a name that starts with <c>Declares</c> is the same
    ///     test for a different name. The walk asks one before it asks the compiler
    ///     what a node calls. Most compilations declare few of these members, and
    ///     the question to the compiler is most of the cost of the analyzer. The
    ///     answer comes from the names that the compilation declares, with no
    ///     binding.
    /// </remarks>
    public bool DeclaresAdd => this.declaresAdd.Value;

    /// <summary>
    ///     True when the compilation declares a <c>GetAwaiter</c> method. An
    ///     await calls it, and then the members of the awaiter that it gives.
    /// </summary>
    public bool DeclaresAwaiters => this.declaresAwaiters.Value;

    /// <summary>
    ///     True when the compilation declares a conversion operator. The walk
    ///     asks the compiler for the conversion of each expression only then.
    /// </summary>
    public bool DeclaresConversions => this.declaresConversions.Value;

    /// <summary>True when the compilation declares a <c>Deconstruct</c> method.</summary>
    public bool DeclaresDeconstruct => this.declaresDeconstruct.Value;

    /// <summary>True when the compilation declares a <c>Dispose</c> method.</summary>
    public bool DeclaresDispose => this.declaresDispose.Value;

    /// <summary>True when the compilation declares a <c>DisposeAsync</c> method.</summary>
    public bool DeclaresDisposeAsync => this.declaresDisposeAsync.Value;

    /// <summary>True when the compilation declares a <c>GetEnumerator</c> method.</summary>
    public bool DeclaresEnumerators => this.declaresEnumerators.Value;

    /// <summary>True when the compilation declares a <c>GetAsyncEnumerator</c> method.</summary>
    public bool DeclaresAsyncEnumerators => this.declaresAsyncEnumerators.Value;

    /// <summary>
    ///     True when the compilation declares an <c>AppendFormatted</c> method.
    ///     An interpolated string handler has one.
    /// </summary>
    public bool DeclaresHandlers => this.declaresHandlers.Value;

    /// <summary>True when the compilation declares an indexer.</summary>
    public bool DeclaresIndexers => this.declaresIndexers.Value;

    /// <summary>True when the compilation declares an operator or a conversion.</summary>
    public bool DeclaresOperators => this.declaresOperators.Value;

    /// <summary>
    ///     The members of the compilation that run code where a lambda shows no
    ///     call. The walk reads the declarations one time, at the first question.
    /// </summary>
    public DeclaredCode DeclaredCode => this.declaredCode.Value;

    /// <summary>
    ///     True when the compilation declares a member that code of the platform
    ///     calls on an object which it gets. Most compilations declare one, and a
    ///     compilation that declares none has no such call to follow.
    /// </summary>
    public bool DeclaresPlatformMembers => this.declaresPlatformMembers.Value;

    /// <summary>
    ///     True when the compilation declares a record. The <c>ToString</c> and
    ///     the <c>Deconstruct</c> of a record read its properties.
    /// </summary>
    public bool DeclaresRecords => this.declaresRecords.Value;

    /// <summary>
    ///     True when the compilation declares a <c>Slice</c> method. A range calls
    ///     it.
    /// </summary>
    public bool DeclaresSlice => this.declaresSlice.Value;

    /// <summary>
    ///     True when the compilation declares a static constructor. A creation
    ///     and a simple name can run one.
    /// </summary>
    public bool DeclaresStaticConstructors => this.declaresStaticConstructors.Value;

    /// <summary>True when the compilation declares a <c>ToString</c> method.</summary>
    public bool DeclaresToString => this.declaresToString.Value;

    /// <summary>
    ///     True when the compilation declares <c>operator true</c>. A condition
    ///     on a value of that type calls it.
    /// </summary>
    public bool DeclaresTruth => this.declaresTruth.Value;

    /// <summary>
    ///     The members that the compilation declares, of those that code of the
    ///     platform calls on an object which it gets. They are <c>CompareTo</c>,
    ///     <c>Equals</c>, <c>GetHashCode</c>, and <c>ToString</c>.
    /// </summary>
    public PlatformCallbacks DeclaredCallbacks => this.declaredCallbacks.Value;

    /// <summary>
    ///     True when the compilation declares a member that a collection of the
    ///     platform calls. The collection calls it on an element, on a key, or on
    ///     a comparer that it keeps.
    /// </summary>
    public bool DeclaresKeyMembers =>
        (this.DeclaredCallbacks & ~PlatformCallbacks.Text) != PlatformCallbacks.None || this.declaresCompare.Value;

    /// <summary><c>ToString</c> of <c>object</c>, which an interpolation calls.</summary>
    public IMethodSymbol? ObjectToString { get; }

    /// <summary>
    ///     <c>ToString</c> of <c>IFormattable</c>, which an interpolation calls on
    ///     an object that implements it.
    /// </summary>
    public IMethodSymbol? FormattableToString => this.formattableToString.Value;

    /// <summary>
    ///     <c>TryFormat</c> of <c>ISpanFormattable</c>. An interpolation calls it,
    ///     and not <see cref="FormattableToString" />, on an object that
    ///     implements it.
    /// </summary>
    public IMethodSymbol? SpanFormattableTryFormat => this.spanFormattableTryFormat.Value;

    /// <summary><c>Equals</c> of <c>object</c>, with one parameter.</summary>
    public IMethodSymbol? ObjectEquals { get; }

    /// <summary><c>GetHashCode</c> of <c>object</c>.</summary>
    public IMethodSymbol? ObjectGetHashCode { get; }

    /// <summary><c>Dispose</c> of <c>IDisposable</c>, which a <c>using</c> calls.</summary>
    public IMethodSymbol? DisposableDispose { get; }

    /// <summary>
    ///     <c>DisposeAsync</c> of <c>IAsyncDisposable</c>, which an
    ///     <c>await using</c> calls.
    /// </summary>
    public IMethodSymbol? AsyncDisposableDisposeAsync => this.asyncDisposableDisposeAsync.Value;

    /// <summary>The methods that an override in the compilation replaces.</summary>
    public OverrideIndex Overrides { get; }

    /// <summary>The properties of interfaces that one property of a type implements together.</summary>
    public ImplementationIndex Implementations { get; }

    // Each gate from Declares is only for speed. A search for a member that the compilation does
    // not declare finds no body to read, thus a true value changes no rule. An explicit member of
    // an interface has the name of the interface before its own name.
    private static Lazy<bool> Declares(Compilation compilation, string name) =>
        new(() =>
            compilation.ContainsSymbolsWithName(
                predicate: declared =>
                    declared == name || declared.EndsWith(value: "." + name, comparisonType: StringComparison.Ordinal),
                filter: SymbolFilter.Member));

    /// <summary>
    ///     False for a compilation that is not the library and does not reference
    ///     it. That code has no loop block.
    /// </summary>
    public bool HasLibrary => !this.library.IsEmpty;

    /// <summary>A member of one of the assemblies of the library.</summary>
    public bool IsSodaFlow(ISymbol? symbol) =>
        symbol?.ContainingAssembly is { } assembly && this.library.Contains(assembly);

    /// <summary>
    ///     True for an assembly that is the library or references it. Code of
    ///     such an assembly can know that a value is a cell, and can sample it. Code
    ///     of each other assembly cannot. A list or a query of the platform only
    ///     keeps a cell, gives it back, or gives it to a function of the caller.
    /// </summary>
    public bool CanKnowTheLibrary(IAssemblySymbol? assembly) =>
        assembly == null
        || this.knowsTheLibrary.GetOrAdd(
            key: assembly,
            valueFactory: candidate =>
                this.library.Contains(candidate)
                || candidate.Modules.Any(module => module.ReferencedAssemblySymbols.Any(this.library.Contains)));

    /// <summary>
    ///     True for a type whose values can have a state. Such a type is a type of
    ///     the library, a type of this compilation, a delegate, or a type made from
    ///     one of those. A <c>Lazy</c> and a comparer are such types also, because
    ///     each can have a function. A number, a string, and a type of the platform
    ///     with no such part cannot.
    /// </summary>
    public bool CanHoldState(ITypeSymbol? type, IAssemblySymbol compilation) =>
        this.CanHoldState(type: type, compilation: compilation, depth: 0);

    private bool CanHoldState(ITypeSymbol? type, ISymbol compilation, int depth) =>
        type switch
        {
            null => false,
            ITypeParameterSymbol => true,
            IArrayTypeSymbol array =>
                this.CanHoldState(type: array.ElementType, compilation: compilation, depth: depth),
            // An object can be a value of each type, thus it can be one that has a state.
            INamedTypeSymbol { SpecialType: SpecialType.System_Object } => true,
            // A collection that is not generic has objects as its elements, and its enumerator
            // gives them.
            INamedTypeSymbol { IsGenericType: false } collection when IsEnumerated(collection) => true,
            INamedTypeSymbol { SpecialType: not SpecialType.None } or INamedTypeSymbol { TypeKind: TypeKind.Enum } =>
                false,
            INamedTypeSymbol named =>
                named.TypeKind == TypeKind.Delegate
                || IsLazy(named)
                || IsComparer(named)
                || this.IsSodaFlow(named)
                || SymbolEqualityComparer.Default.Equals(x: named.ContainingAssembly, y: compilation)
                // A type in a generic type, such as the values of a dictionary, has the arguments
                // of that type.
                || (depth < 3
                    && (named.TypeArguments.Any(argument =>
                            this.CanHoldState(type: argument, compilation: compilation, depth: depth + 1))
                        || this.CanHoldState(
                            type: named.ContainingType,
                            compilation: compilation,
                            depth: depth + 1))),
            _ => false
        };

    /// <summary>
    ///     True for <c>System.Lazy</c> and <c>System.Threading.ThreadLocal</c>.
    ///     Each keeps the function that makes its value, and runs that function
    ///     at the first read of <c>Value</c>. A <c>ThreadLocal</c> runs it again
    ///     on each other thread.
    /// </summary>
    public static bool IsLazy(ITypeSymbol? type) =>
        type?.OriginalDefinition is INamedTypeSymbol
        {
            Name: "Lazy",
            ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
        }
        or INamedTypeSymbol
        {
            Name: "ThreadLocal",
            ContainingNamespace:
            {
                Name: "Threading",
                ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true }
            }
        };

    /// <summary>
    ///     True for a comparer: <c>IComparer</c> or <c>IEqualityComparer</c> of the
    ///     platform, or a type that is one of them. The code that gets a comparer
    ///     calls it, as it calls a function.
    /// </summary>
    public static bool IsComparer(ITypeSymbol? type) =>
        type is INamedTypeSymbol named
        && (IsComparerInterface(named)
            // No special type, delegate, or enum is a comparer. The test comes before AllInterfaces,
            // which the compiler makes anew at each call.
            || (named is { SpecialType: SpecialType.None, TypeKind: not (TypeKind.Delegate or TypeKind.Enum) }
                && named.AllInterfaces.Any(IsComparerInterface)));

    /// <summary>True for <c>IComparer</c> or <c>IEqualityComparer</c> of the platform.</summary>
    public static bool IsComparerInterface(INamedTypeSymbol type) =>
        type is { TypeKind: TypeKind.Interface, Name: "IComparer" or "IEqualityComparer" }
        && type.ContainingNamespace?.ToDisplayString() is "System.Collections.Generic" or "System.Collections";

    /// <summary>True for an <c>IComparable</c> interface of the platform.</summary>
    public static bool IsComparableInterface(INamedTypeSymbol type) =>
        type is { TypeKind: TypeKind.Interface, Name: "IComparable" } && IsSystem(type.ContainingNamespace);

    /// <summary>True for <c>IEquatable</c> of the platform.</summary>
    public static bool IsEquatableInterface(INamedTypeSymbol type) =>
        type is { TypeKind: TypeKind.Interface, Name: "IEquatable" } && IsSystem(type.ContainingNamespace);

    /// <summary>True for an <c>IEnumerable</c> interface of the platform.</summary>
    public static bool IsEnumerableInterface(INamedTypeSymbol type) =>
        type is { TypeKind: TypeKind.Interface, Name: "IEnumerable" } && IsCollections(type.ContainingNamespace);

    /// <summary>True for an <c>IEnumerator</c> interface of the platform.</summary>
    public static bool IsEnumeratorInterface(INamedTypeSymbol type) =>
        type is { TypeKind: TypeKind.Interface, Name: "IEnumerator" } && IsCollections(type.ContainingNamespace);

    /// <summary>
    ///     The type of the elements of a sequence: an array, a span, or a type
    ///     that is <c>IEnumerable</c> of some type. Null for each other type, and
    ///     for a string.
    /// </summary>
    public static ITypeSymbol? ElementTypeOf(ITypeSymbol? type) =>
        type switch
        {
            IArrayTypeSymbol array => array.ElementType,
            INamedTypeSymbol { SpecialType: SpecialType.System_String } => null,
            INamedTypeSymbol { Name: "Span" or "ReadOnlySpan", TypeArguments.Length: 1 } span
                when IsSystem(span.ContainingNamespace) => span.TypeArguments[0],
            INamedTypeSymbol named =>
                named.AllInterfaces
                    .Insert(index: 0, item: named)
                    .FirstOrDefault(static candidate => candidate.IsGenericType && IsEnumerableInterface(candidate))
                    ?.TypeArguments[0],
            _ => null
        };

    /// <summary>
    ///     True for a type whose values a callee enumerates or reads as elements:
    ///     an array, a span, or a type that is <c>IEnumerable</c>. A string is not
    ///     one here.
    /// </summary>
    public static bool IsSequence(ITypeSymbol? type) =>
        type switch
        {
            IArrayTypeSymbol => true,
            INamedTypeSymbol { SpecialType: SpecialType.System_String } => false,
            INamedTypeSymbol named =>
                IsEnumerableInterface(named)
                || named.AllInterfaces.Any(IsEnumerableInterface)
                || (named.Name is "Span" or "ReadOnlySpan" && IsSystem(named.ContainingNamespace)),
            _ => false
        };

    /// <summary>True for a type that is an <c>IEnumerator</c> of the platform.</summary>
    public static bool IsEnumerator(ITypeSymbol? type) =>
        type is INamedTypeSymbol named
        && (IsEnumeratorInterface(named) || named.AllInterfaces.Any(IsEnumeratorInterface));

    /// <summary>
    ///     True for a type whose values a callee with no body to read enumerates:
    ///     a sequence, or an enumerator that the callee moves.
    /// </summary>
    public static bool IsEnumerated(ITypeSymbol? type) => IsSequence(type) || IsEnumerator(type);

    /// <summary>
    ///     True for the type that an async iterator returns:
    ///     <c>IAsyncEnumerable</c> or <c>IAsyncEnumerator</c> of the platform.
    /// </summary>
    public static bool IsAsyncEnumerated(ITypeSymbol type) =>
        type is INamedTypeSymbol
        {
            TypeKind: TypeKind.Interface, Name: "IAsyncEnumerable" or "IAsyncEnumerator"
        } named
        && IsCollections(named.ContainingNamespace);

    /// <summary>
    ///     True for a member of the platform that gives a task that is complete.
    ///     Such a member is <c>CompletedTask</c>, <c>FromResult</c>,
    ///     <c>FromException</c>, or <c>FromCanceled</c> of <c>Task</c> or of
    ///     <c>ValueTask</c>. A constructor of <c>ValueTask</c> that gets a value
    ///     is such a member also. A task that keeps an exception is complete.
    /// </summary>
    public static bool MakesACompleteTask(ISymbol? member) =>
        member switch
        {
            IPropertySymbol { Name: "CompletedTask" }
                or IMethodSymbol { Name: "FromResult" or "FromException" or "FromCanceled" } =>
                IsTask(member.ContainingType),
            IMethodSymbol { MethodKind: MethodKind.Constructor } constructor =>
                constructor.ContainingType.Name == "ValueTask"
                && IsTask(constructor.ContainingType)
                && constructor.OriginalDefinition.Parameters.All(static parameter =>
                    parameter.Type is ITypeParameterSymbol),
            _ => false
        };

    /// <summary>
    ///     The property of the backing field that the <c>field</c> keyword names.
    ///     The walk keeps the state of an automatic property on the property, thus
    ///     the keyword is a name of the property. Null for each other expression.
    /// </summary>
    /// <param name="expression">The expression.</param>
    /// <param name="symbol">The symbol of the expression.</param>
    public static IPropertySymbol? PropertyOfTheFieldKeyword(SyntaxNode expression, ISymbol? symbol) =>
        expression.RawKind == FieldKeywordKind && symbol is IFieldSymbol { AssociatedSymbol: IPropertySymbol property }
            ? property
            : null;

    /// <summary>
    ///     True for <c>TryGetValue</c> of a dictionary class of the platform.
    ///     The method only reads the dictionary. It gives its out argument the
    ///     value at the key, or the default value where the dictionary does not
    ///     have the key.
    /// </summary>
    public static bool IsTryGetValueOfADictionary(ISymbol method) =>
        method is IMethodSymbol
        {
            Name: "TryGetValue",
            ContainingType:
            {
                Name: "Dictionary" or "ConcurrentDictionary" or "SortedDictionary" or "SortedList",
                Arity: 2
            } dictionary
        }
        && IsPlatform(dictionary);

    /// <summary>
    ///     True for a property with a backing field and a setter with code. The
    ///     setter gives the field its value, which can be different from the
    ///     value that the property gets. Thus, a write of such a property does
    ///     not give the property its value. The walk reads the setter for that.
    /// </summary>
    /// <remarks>
    ///     The walk keeps the state of the backing field on the property: see
    ///     <see cref="PropertyOfTheFieldKeyword" />. An automatic accessor, or
    ///     the <c>field</c> keyword, shows that the property has a backing field.
    /// </remarks>
    public static bool SetterWritesTheField(IPropertySymbol property) =>
        property.SetMethod is { DeclaringSyntaxReferences: { Length: 1 } references }
        && references[0].GetSyntax() is AccessorDeclarationSyntax { Parent: AccessorListSyntax accessors } setter
        && (setter.Body != null || setter.ExpressionBody != null)
        && (accessors.Accessors.Any(static accessor => accessor is { Body: null, ExpressionBody: null })
            || accessors.DescendantNodes().Any(static node => node.RawKind == FieldKeywordKind));

    /// <summary>
    ///     True for an event of this compilation with no accessors in its
    ///     declaration. Such an event keeps its handlers in a field of its own.
    ///     The code of its type can call it as a delegate.
    /// </summary>
    public static bool IsFieldLikeEvent(ISymbol? symbol) =>
        symbol is IEventSymbol { DeclaringSyntaxReferences.Length: 1 } happening
        && happening.DeclaringSyntaxReferences[0].GetSyntax() is VariableDeclaratorSyntax;

    /// <summary>True for <c>Task</c> or <c>ValueTask</c> of the platform, with or without a result.</summary>
    public static bool IsTask(INamedTypeSymbol? type) =>
        type is { Name: "Task" or "ValueTask" }
        && type.ContainingNamespace?.ToDisplayString() == "System.Threading.Tasks";

    /// <summary>
    ///     True for <c>Exchange</c> and <c>CompareExchange</c> of
    ///     <c>Interlocked</c>. The result is the value that the location had, and
    ///     not one of the values that the callee got.
    /// </summary>
    public static bool IsExchange(IMethodSymbol definition) =>
        definition is { Name: "Exchange" or "CompareExchange", ContainingType: { Name: "Interlocked" } owner }
        && owner.ContainingNamespace?.ToDisplayString() == "System.Threading";

    /// <summary>
    ///     True for a method of a serializer that writes a value. Such a method
    ///     enumerates each sequence in the value, and reads the public properties
    ///     of each object in it. The rows are <c>JsonSerializer</c> of
    ///     <c>System.Text.Json</c>, <c>JsonConvert</c> and <c>JsonSerializer</c>
    ///     of <c>Newtonsoft.Json</c>, and <c>XmlSerializer</c>. <c>FromObject</c>
    ///     of the tokens of Json.NET and <c>WriteObject</c> of the data contract
    ///     serializers are rows also.
    /// </summary>
    public static bool IsSerializer(IMethodSymbol definition) =>
        definition.ContainingType is { } owner
        && (owner.Name, owner.ContainingNamespace?.ToDisplayString()) switch
        {
            ("JsonSerializer", "System.Text.Json")
                or ("JsonConvert" or "JsonSerializer", "Newtonsoft.Json")
                or ("XmlSerializer", "System.Xml.Serialization") =>
                definition.Name.StartsWith(value: "Serialize", comparisonType: StringComparison.Ordinal),
            ("JToken" or "JObject" or "JArray", "Newtonsoft.Json.Linq") => definition.Name == "FromObject",
            ("XmlObjectSerializer" or "DataContractSerializer", "System.Runtime.Serialization")
                or ("DataContractJsonSerializer", "System.Runtime.Serialization.Json") =>
                definition.Name == "WriteObject",
            _ => false
        };

    // The library of a serializer. The tokens of Json.NET are in Json.NET, and the nodes of
    // System.Text.Json are in System.Text.Json. The serializer of JSON data contracts is one of the
    // data contract serializers.
    private static string? LibraryOf(ISymbol serializer) =>
        serializer.ContainingType?.ContainingNamespace?.ToDisplayString() switch
        {
            "Newtonsoft.Json.Linq" => "Newtonsoft.Json",
            "System.Text.Json.Nodes" => "System.Text.Json",
            "System.Runtime.Serialization.Json" => DataContracts,
            var other => other
        };

    private const string DataContracts = "System.Runtime.Serialization";

    /// <summary>
    ///     True for a member of LINQ to XML that puts content into a node in the
    ///     call. That is a constructor of <c>XElement</c> or of <c>XDocument</c>,
    ///     and each method that adds or replaces content. The member has its
    ///     content as <c>object</c>, and enumerates each sequence in it.
    ///     <c>XStreamingElement</c> is not here, because it keeps its content.
    /// </summary>
    public static bool TakesXmlContent(IMethodSymbol definition) =>
        definition.ContainingType is { Name: "XElement" or "XDocument" or "XContainer" or "XNode" } owner
        && IsLinqToXml(owner)
        && (definition.MethodKind == MethodKind.Constructor
            || definition.Name
                is "Add"
                or "AddFirst"
                or "AddAfterSelf"
                or "AddBeforeSelf"
                or "ReplaceWith"
                or "ReplaceNodes"
                or "ReplaceAll"
                or "ReplaceAttributes");

    /// <summary>
    ///     True for a method of <c>XStreamingElement</c> that writes the element.
    ///     The element enumerates the content that it kept at that time.
    /// </summary>
    public static bool WritesXmlContent(IMethodSymbol definition) =>
        definition is { Name: "ToString" or "Save" or "WriteTo", ContainingType: { Name: "XStreamingElement" } owner }
        && IsLinqToXml(owner);

    private static bool IsLinqToXml(ISymbol type) => type.ContainingNamespace?.ToDisplayString() == "System.Xml.Linq";

    /// <summary>
    ///     True for <c>Create&lt;T&gt;</c> of <c>JsonValue</c>. The node keeps
    ///     the value, and a write of the node writes the value with
    ///     <c>System.Text.Json</c>.
    /// </summary>
    public static bool KeepsAJsonValue(IMethodSymbol definition) =>
        definition is { Name: "Create", IsGenericMethod: true, ContainingType: { Name: "JsonValue" } owner }
        && IsJsonNodes(owner);

    /// <summary>
    ///     True for a method of a node of <c>System.Text.Json.Nodes</c> that
    ///     writes the node: <c>ToJsonString</c>, <c>WriteTo</c>, and
    ///     <c>ToString</c>. The node writes each value that it keeps.
    /// </summary>
    public static bool WritesAJsonNode(IMethodSymbol definition) =>
        definition is
        {
            Name: "ToJsonString" or "WriteTo" or "ToString",
            ContainingType: { Name: "JsonNode" or "JsonValue" or "JsonObject" or "JsonArray" } owner
        }
        && IsJsonNodes(owner);

    private static bool IsJsonNodes(ISymbol type) =>
        type.ContainingNamespace?.ToDisplayString() == "System.Text.Json.Nodes";

    /// <summary>
    ///     True for a property that the serializer reads. It is public, it is
    ///     not an indexer, and it has no attribute that tells this serializer
    ///     to ignore it. <c>XmlSerializer</c> reads only a property that it can
    ///     also set, or a property whose type is a collection and not an array.
    ///     Json.NET reads only the members that it opts in of a type with
    ///     <c>MemberSerialization.OptIn</c>, and no property with
    ///     <c>MemberSerialization.Fields</c>. For the data contract serializers,
    ///     see <see cref="IsDataMember" />.
    /// </summary>
    public static bool IsSerialized(IPropertySymbol property, IMethodSymbol serializer, SerializerOptions options) =>
        property is { IsStatic: false, IsIndexer: false, GetMethod: not null }
        && LibraryOf(serializer) switch
        {
            DataContracts => IsDataMember(property),
            "Newtonsoft.Json" when MemberSerializationOf(property.ContainingType) is not OptOut and var mode =>
                mode == OptIn && IsOptedIn(property),
            _ => (property is
                  {
                      DeclaredAccessibility: Accessibility.Public,
                      GetMethod.DeclaredAccessibility: Accessibility.Public
                  }
                  || IsIncluded(member: property, serializer: serializer))
                 && ((serializer.ContainingType?.Name != "XmlSerializer" && !options.SkipsReadOnlyProperties)
                     || property.SetMethod is { DeclaredAccessibility: Accessibility.Public }
                     || (serializer.ContainingType?.Name == "XmlSerializer"
                         && property.Type is not IArrayTypeSymbol
                         && IsSequence(property.Type)))
        }
        && !IsIgnored(member: property, serializer: serializer);

    /// <summary>
    ///     True for a field that the serializer writes. It is public, and the
    ///     serializer writes fields, or it has the attribute that includes it.
    ///     Json.NET writes each field with <c>MemberSerialization.Fields</c>.
    /// </summary>
    public static bool IsSerialized(IFieldSymbol field, IMethodSymbol serializer, SerializerOptions options) =>
        field is { IsStatic: false, IsConst: false, IsImplicitlyDeclared: false }
        && LibraryOf(serializer) switch
        {
            DataContracts => IsDataMember(field),
            "Newtonsoft.Json" when MemberSerializationOf(field.ContainingType) is not OptOut and var mode =>
                mode == Fields || IsOptedIn(field),
            _ => (field.DeclaredAccessibility == Accessibility.Public
                  && options.WritesFields
                  && !(field.IsReadOnly && options.SkipsReadOnlyFields))
                 || IsIncluded(member: field, serializer: serializer)
        }
        && !IsIgnored(member: field, serializer: serializer);

    /// <summary>
    ///     True for a member that a data contract serializer writes. Of a type
    ///     with <c>DataContract</c>, that is each member with <c>DataMember</c>.
    ///     Of a type with <c>Serializable</c>, it is each field that has no
    ///     <c>NonSerialized</c>. Of each other type, it is each public member
    ///     that the serializer can also set and that has no
    ///     <c>IgnoreDataMember</c>.
    /// </summary>
    private static bool IsDataMember(ISymbol member) =>
        HasAttribute(symbol: member.ContainingType, name: "DataContractAttribute", space: DataContracts)
            ? HasAttribute(symbol: member, name: "DataMemberAttribute", space: DataContracts)
            : HasAttribute(symbol: member.ContainingType, name: "SerializableAttribute", space: "System")
                ? member is IFieldSymbol
                  && !HasAttribute(symbol: member, name: "NonSerializedAttribute", space: "System")
                : member
                      is IPropertySymbol
                      {
                          DeclaredAccessibility: Accessibility.Public,
                          GetMethod.DeclaredAccessibility: Accessibility.Public,
                          SetMethod.DeclaredAccessibility: Accessibility.Public
                      }
                      or IFieldSymbol { DeclaredAccessibility: Accessibility.Public, IsReadOnly: false }
                  && !HasAttribute(symbol: member, name: "IgnoreDataMemberAttribute", space: DataContracts);

    // The values of MemberSerialization of Json.NET.
    private const int OptOut = 0;
    private const int OptIn = 1;
    private const int Fields = 2;

    // How Json.NET chooses the members of a type. The JsonObject of the type, or of the nearest base
    // type with one, says it in its first argument or in its named argument. With no JsonObject, a
    // DataContract of the type or of a base type gives OptIn.
    private static int MemberSerializationOf(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current != null; current = current.BaseType)
        {
            if (current.GetAttributes()
                    .FirstOrDefault(static attribute =>
                        attribute.AttributeClass is { Name: "JsonObjectAttribute" } found
                        && found.ContainingNamespace?.ToDisplayString() == "Newtonsoft.Json")
                is { } chosen)
            {
                return chosen.ConstructorArguments.Concat(chosen.NamedArguments.Select(static pair => pair.Value))
                        .FirstOrDefault(static argument => argument.Type is { Name: "MemberSerialization" })
                    is { Value: int mode }
                    ? mode
                    : OptOut;
            }
        }

        return IsDataContract(type) ? OptIn : OptOut;
    }

    private static bool IsDataContract(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current != null; current = current.BaseType)
        {
            if (HasAttribute(symbol: current, name: "DataContractAttribute", space: DataContracts))
            {
                return true;
            }
        }

        return false;
    }

    // Of a type with OptIn, Json.NET writes a member with JsonProperty, and also a member with
    // DataMember where the type is a data contract. A run found that it does not write a member with
    // only DataMember of a different type.
    private static bool IsOptedIn(ISymbol member) =>
        HasAttribute(symbol: member, name: "JsonPropertyAttribute", space: "Newtonsoft.Json")
        || (HasAttribute(symbol: member, name: "DataMemberAttribute", space: DataContracts)
            && IsDataContract(member.ContainingType));

    private static bool HasAttribute(ISymbol symbol, string name, string space) =>
        symbol.GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass is { } found
                && found.Name == name
                && found.ContainingNamespace?.ToDisplayString() == space);

    /// <summary>
    ///     The method that Json.NET and <c>XmlSerializer</c> call before they
    ///     write a member. It is a public <c>ShouldSerialize</c> method with the
    ///     name of the member, no parameter, and a result of type <c>bool</c>.
    ///     Null when the type has no such method.
    /// </summary>
    public static IMethodSymbol? ShouldSerializeOf(ISymbol member, IMethodSymbol serializer)
    {
        if (LibraryOf(serializer) is not ("Newtonsoft.Json" or "System.Xml.Serialization"))
        {
            return null;
        }

        string name = "ShouldSerialize" + member.Name;

        for (INamedTypeSymbol? current = member.ContainingType; current != null; current = current.BaseType)
        {
            if (current.GetMembers(name)
                    .OfType<IMethodSymbol>()
                    .FirstOrDefault(static test =>
                        test is
                        {
                            DeclaredAccessibility: Accessibility.Public,
                            Parameters.IsEmpty: true,
                            ReturnType.SpecialType: SpecialType.System_Boolean
                        })
                is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    ///     The getter that Json.NET and <c>XmlSerializer</c> read before they
    ///     write a member. It is the public getter of a public property of type
    ///     <c>bool</c> with the name of the member and <c>Specified</c>. Json.NET
    ///     reads it also where an ignore attribute is on that property. Null when
    ///     the type has no such property.
    /// </summary>
    public static IMethodSymbol? SpecifiedOf(ISymbol member, IMethodSymbol serializer)
    {
        if (LibraryOf(serializer) is not ("Newtonsoft.Json" or "System.Xml.Serialization"))
        {
            return null;
        }

        string name = member.Name + "Specified";

        for (INamedTypeSymbol? current = member.ContainingType; current != null; current = current.BaseType)
        {
            if (current.GetMembers(name)
                    .OfType<IPropertySymbol>()
                    .FirstOrDefault(static flag =>
                        flag is
                        {
                            IsStatic: false,
                            DeclaredAccessibility: Accessibility.Public,
                            Type.SpecialType: SpecialType.System_Boolean,
                            GetMethod.DeclaredAccessibility: Accessibility.Public
                        })
                is { GetMethod: { } read })
            {
                return read;
            }
        }

        return null;
    }

    // Each serializer obeys only the ignore attribute of its own library. Json.NET also skips a field
    // with NonSerialized, and a member with IgnoreDataMember of a type that is not OptIn. Condition is
    // the one named argument of JsonIgnore. Each value but Always (1) reads the value before it
    // decides.
    private static bool IsIgnored(ISymbol member, ISymbol serializer) =>
        LibraryOf(serializer) is { } library
        && (member.GetAttributes()
                .Any(attribute =>
                    attribute.AttributeClass is { } found
                    && (found.Name, found.ContainingNamespace?.ToDisplayString(), library)
                    is ("JsonIgnoreAttribute", "System.Text.Json.Serialization", "System.Text.Json")
                    or ("JsonIgnoreAttribute", "Newtonsoft.Json", "Newtonsoft.Json")
                    or ("XmlIgnoreAttribute", "System.Xml.Serialization", "System.Xml.Serialization")
                    or ("NonSerializedAttribute", "System", "Newtonsoft.Json")
                    && attribute.NamedArguments.All(static argument => argument.Value.Value is 1))
            || (library == "Newtonsoft.Json"
                && HasAttribute(symbol: member, name: "IgnoreDataMemberAttribute", space: DataContracts)
                && MemberSerializationOf(member.ContainingType) != OptIn));

    /// <summary>
    ///     The converter that a <c>JsonConverter</c> attribute of a member or a
    ///     type names, of <c>System.Text.Json</c> or of Json.NET.
    /// </summary>
    public static INamedTypeSymbol? ConverterOf(ISymbol member) =>
        member.GetAttributes()
            .Where(static attribute =>
                attribute.AttributeClass is { Name: "JsonConverterAttribute" } found
                && found.ContainingNamespace?.ToDisplayString()
                    is "System.Text.Json.Serialization"
                    or "Newtonsoft.Json")
            .Select(static attribute => attribute.ConstructorArguments.FirstOrDefault().Value)
            .OfType<INamedTypeSymbol>()
            .FirstOrDefault();

    /// <summary>
    ///     The method of a converter that writes a value: <c>Write</c> for
    ///     <c>System.Text.Json</c> and <c>WriteJson</c> for Json.NET. It gets the
    ///     value as its second parameter. Null when the code has no such method.
    /// </summary>
    public static IMethodSymbol? WriteOf(INamedTypeSymbol converter, IMethodSymbol serializer)
    {
        string name = WritesTheDeclaredType(serializer) ? "Write" : "WriteJson";

        for (INamedTypeSymbol? current = converter;
             current is { DeclaringSyntaxReferences.Length: > 0 };
             current = current.BaseType)
        {
            if (current.GetMembers(name)
                    .OfType<IMethodSymbol>()
                    .FirstOrDefault(static write => write is { IsAbstract: false, Parameters.Length: 3 })
                is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    ///     The type that a converter of <c>System.Text.Json</c> writes: the type
    ///     argument of its base type <c>JsonConverter</c>.
    /// </summary>
    public static ITypeSymbol? HandledBy(INamedTypeSymbol converter)
    {
        for (INamedTypeSymbol? current = converter; current != null; current = current.BaseType)
        {
            if (current is { Name: "JsonConverter", TypeArguments.Length: 1 }
                && current.ContainingNamespace?.ToDisplayString() == "System.Text.Json.Serialization")
            {
                return current.TypeArguments[0];
            }
        }

        return null;
    }

    /// <summary>
    ///     True for a call of a conditional method that the compiler removes from
    ///     the tree. No condition of the method is a symbol that the tree defines.
    ///     The compiler then also removes the receiver and the arguments.
    /// </summary>
    /// <remarks>
    ///     A <c>#define</c> must come before the first token of a file, thus it
    ///     applies to each call. The walk ignores an <c>#undef</c>, which keeps a
    ///     call that the compiler can remove. That is the careful side.
    /// </remarks>
    public bool IsRemovedFrom(SyntaxTree tree, IMethodSymbol method)
    {
        // A partial method with no second part has no code, and the compiler removes each call of it.
        if (method is { IsPartialDefinition: true, PartialImplementationPart: null })
        {
            return true;
        }

        if (!method.IsConditional)
        {
            return false;
        }

        // An override has the conditions of the method that it overrides.
        string[] conditions =
        [
            .. Overridden(method)
                .SelectMany(static declared => declared.GetAttributes())
                .Where(static attribute =>
                    attribute.AttributeClass is { Name: "ConditionalAttribute", ContainingNamespace: { } space }
                    && space.ToDisplayString() == "System.Diagnostics")
                .Select(static attribute => attribute.ConstructorArguments.FirstOrDefault().Value)
                .OfType<string>()
        ];

        ImmutableHashSet<string> defined =
            this.definedSymbols.GetOrAdd(
                key: tree,
                valueFactory: static found =>
                    found.Options.PreprocessorSymbolNames
                        .Concat(
                            found.GetRoot()
                                .GetFirstToken(includeZeroWidth: true)
                                .LeadingTrivia
                                .Select(static trivia => trivia.GetStructure())
                                .OfType<DefineDirectiveTriviaSyntax>()
                                .Select(static directive => directive.Name.ValueText))
                        .ToImmutableHashSet(StringComparer.Ordinal));

        return !conditions.Any(defined.Contains);

        static IEnumerable<IMethodSymbol> Overridden(IMethodSymbol first)
        {
            for (IMethodSymbol? current = first; current != null; current = current.OverriddenMethod)
            {
                yield return current;
            }
        }
    }

    /// <summary>
    ///     True for a member that the serializer writes at each accessibility:
    ///     one with <c>JsonInclude</c> for <c>System.Text.Json</c>, and one with
    ///     <c>JsonProperty</c> for Json.NET.
    /// </summary>
    private static bool IsIncluded(ISymbol member, ISymbol serializer) =>
        LibraryOf(serializer) is { } library
        && member.GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass is { } found
                && (found.Name, found.ContainingNamespace?.ToDisplayString(), library)
                is ("JsonIncludeAttribute", "System.Text.Json.Serialization", "System.Text.Json")
                or ("JsonPropertyAttribute", "Newtonsoft.Json", "Newtonsoft.Json"));

    /// <summary>
    ///     True for <c>System.Text.Json</c> and its nodes. It writes the
    ///     properties of the type that the call or the property names, and not
    ///     those of the type of the object.
    /// </summary>
    public static bool WritesTheDeclaredType(IMethodSymbol serializer) => LibraryOf(serializer) == "System.Text.Json";

    /// <summary>
    ///     True for a type with <c>JsonDerivedType</c> or <c>JsonPolymorphic</c>.
    ///     <c>System.Text.Json</c> then writes the properties of the type of the
    ///     object.
    /// </summary>
    public static bool IsPolymorphic(ISymbol type) =>
        type.GetAttributes()
            .Any(static attribute =>
                attribute.AttributeClass is { Name: "JsonDerivedTypeAttribute" or "JsonPolymorphicAttribute" } found
                && found.ContainingNamespace?.ToDisplayString() == "System.Text.Json.Serialization");

    /// <summary>
    ///     True for a member of <c>System.Activator</c>, or of a type in
    ///     <c>System.Reflection</c>.
    /// </summary>
    public static bool IsReflection(ISymbol member) =>
        member.ContainingType is { } owner
        && (owner.ContainingNamespace?.ToDisplayString() == "System.Reflection"
            || (owner.Name == "Activator" && IsSystem(owner.ContainingNamespace)));

    /// <summary>
    ///     True for a constructor or a method whose code uses <c>this</c> as a
    ///     value, and not only as the owner of a member. Such code can give the
    ///     object a second name. The answer for a constructor is the same at each
    ///     creation, and for a method at each call.
    /// </summary>
    /// <remarks>
    ///     The code can also call a method of its type on this, and that method
    ///     can use this as a value. The walk reads such calls to the depth that it
    ///     reads callees. A call by name counts each method of the type with that
    ///     name that is not static.
    /// </remarks>
    public bool GivesThisAway(IMethodSymbol definition) =>
        this.givesThisAway.GetOrAdd(
            key: definition,
            valueFactory: static method =>
                method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
                    is ConstructorDeclarationSyntax or MethodDeclarationSyntax
                && UsesThisAsAValue(
                    code: method.DeclaringSyntaxReferences[0].GetSyntax(),
                    type: method.ContainingType,
                    calls: LoopStateEvaluator.MaxInlineDepth));

    // The name of a method that a call by a simple name, or through this, calls. Null for each other
    // call.
    private static string? NameOfACallOnThis(InvocationExpressionSyntax call) =>
        call.Expression switch
        {
            IdentifierNameSyntax name => name.Identifier.ValueText,
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax name } =>
                name.Identifier.ValueText,
            _ => null
        };

    // True when code uses this as a value, or calls a method of the type on this whose code does.
    private static bool UsesThisAsAValue(SyntaxNode code, INamespaceOrTypeSymbol type, int calls) =>
        code.DescendantNodes()
            .Any(node => node switch
            {
                ThisExpressionSyntax used =>
                    used.Parent is not MemberAccessExpressionSyntax { Expression: var owner } || owner != used,
                InvocationExpressionSyntax call when calls > 0 && NameOfACallOnThis(call) is { } name =>
                    type.GetMembers(name)
                        .Any(member => member is IMethodSymbol { IsStatic: false } method
                                       && method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax()
                                           is MethodDeclarationSyntax called
                                       && UsesThisAsAValue(code: called, type: type, calls: calls - 1)),
                _ => false
            });

    /// <summary>
    ///     True for a field whose object no second name can hold, as the given
    ///     function finds. The answer for a field is the same in each region, and
    ///     the function reads the code of the type of the field.
    /// </summary>
    public bool HoldsItsObjectAlone(IFieldSymbol field, Func<IFieldSymbol, bool> read) =>
        this.holdsItsObjectAlone.GetOrAdd(key: field, valueFactory: read);

    /// <summary>
    ///     True for a method of this compilation whose each return gives an
    ///     object that a creation in its code makes. Each call then gives a new
    ///     object. The answer for a method is the same at each call.
    /// </summary>
    public bool MakesItsResult(IMethodSymbol definition) =>
        this.makesItsResult.GetOrAdd(key: definition, valueFactory: static method => ReturnsOnlyCreations(method));

    // A local function or a lambda in the body has returns of its own. A local that gets a creation in
    // its declaration, and no other value, gives the object of that creation.
    private static bool ReturnsOnlyCreations(ISymbol method)
    {
        if (method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not MethodDeclarationSyntax declared)
        {
            return false;
        }

        if (declared.ExpressionBody is { Expression: var only })
        {
            return IsACreation(expression: only, body: declared);
        }

        if (declared.Body is not { } body)
        {
            return false;
        }

        List<SyntaxNode> returns =
        [
            .. body.DescendantNodes(descendIntoChildren: static node =>
                    node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
                .Where(static node => node is ReturnStatementSyntax or YieldStatementSyntax)
        ];

        return returns.Count > 0
               && returns.All(each =>
                   each is ReturnStatementSyntax { Expression: { } value }
                   && IsACreation(expression: value, body: body));
    }

    private static bool IsACreation(ExpressionSyntax expression, SyntaxNode body) =>
        expression switch
        {
            BaseObjectCreationExpressionSyntax => true,
            ParenthesizedExpressionSyntax { Expression: var inner } => IsACreation(expression: inner, body: body),
            ConditionalExpressionSyntax { WhenTrue: var first, WhenFalse: var second } =>
                IsACreation(expression: first, body: body) && IsACreation(expression: second, body: body),
            IdentifierNameSyntax { Identifier.ValueText: var name } =>
                body.DescendantNodes()
                    .OfType<VariableDeclaratorSyntax>()
                    .Count(declarator => declarator.Identifier.ValueText == name) == 1
                && body.DescendantNodes()
                    .OfType<VariableDeclaratorSyntax>()
                    .Single(declarator => declarator.Identifier.ValueText == name)
                    .Initializer?.Value is BaseObjectCreationExpressionSyntax
                && !body.DescendantNodes()
                    .OfType<IdentifierNameSyntax>()
                    .Any(use => use.Identifier.ValueText == name && IsGiven(use)),
            _ => false
        };

    // True for a use of a name that can give it a value: the target of an assignment, or an argument
    // with ref or out.
    private static bool IsGiven(SyntaxNode use) =>
        (use.Parent is AssignmentExpressionSyntax { Left: var target } && target == use)
        || (use.Parent is ArgumentSyntax argument && !argument.RefKindKeyword.IsKind(SyntaxKind.None));

    /// <summary>
    ///     True for a method that has a parameter whose type is a delegate. Most
    ///     methods have none, and the answer for a method is the same at each call.
    /// </summary>
    public bool TakesAFunction(IMethodSymbol definition) =>
        this.takesAFunction.GetOrAdd(
            key: definition,
            valueFactory: static method =>
                method.Parameters.Any(static parameter => parameter.Type.TypeKind == TypeKind.Delegate));

    /// <summary>
    ///     True for a method that has a parameter whose values a callee
    ///     enumerates. For an extension method, the receiver is the first one.
    /// </summary>
    public bool TakesASequence(IMethodSymbol definition) =>
        this.takesASequence.GetOrAdd(
            key: definition,
            valueFactory: static method => method.Parameters.Any(static parameter => IsEnumerated(parameter.Type)));

    /// <summary>
    ///     True for a type whose values can be a query, or can contain one. It is
    ///     a sequence, an enumerator, or a type made from one of those. A sequence
    ///     of numbers has no other state, but it can be a query that runs a
    ///     function.
    /// </summary>
    /// <remarks>
    ///     The search goes into each type argument at each depth. The type
    ///     arguments of a type have an end, thus the search ends.
    /// </remarks>
    public static bool CanHoldQuery(ITypeSymbol? type) =>
        IsEnumerated(type) || (type is INamedTypeSymbol named && named.TypeArguments.Any(CanHoldQuery));

    /// <summary>
    ///     True for a method of <c>System.Linq.Enumerable</c> that makes a query
    ///     and enumerates nothing. Such a method returns <c>IEnumerable</c> or
    ///     <c>IOrderedEnumerable</c>. Each other method of that class that reads
    ///     its source enumerates it in the call. The same rule is correct for the
    ///     methods of <c>SodaFlow.Functional</c>, such as <c>Choose</c>. It is also
    ///     correct for <c>ImmutableArrayExtensions</c>, whose <c>Select</c>,
    ///     <c>Where</c>, and <c>SelectMany</c> return a query.
    /// </summary>
    /// <remarks>
    ///     The rule is not for code of a different owner: a method there that
    ///     returns a sequence can enumerate its source in the call.
    /// </remarks>
    public static bool MakesQuery(IMethodSymbol method)
    {
        IMethodSymbol definition = (method.ReducedFrom ?? method).OriginalDefinition;

        return definition.ReturnType is INamedTypeSymbol
               {
                   TypeKind: TypeKind.Interface,
                   Name: "IEnumerable" or "IOrderedEnumerable"
               }
               && (IsLinqEnumerable(definition.ContainingType)
                   || IsLinqImmutableArray(definition.ContainingType)
                   || PackagesWithNoGraph.Contains(definition.ContainingAssembly?.Name ?? string.Empty));
    }

    /// <summary>
    ///     True for a type whose object has the elements of a collection
    ///     expression in the order of the code. The types are an array, a span,
    ///     <c>List</c>, <c>ArrayList</c>, and each interface that the compiler
    ///     gives a list or an array for. A set or a sorted collection has a
    ///     different order.
    /// </summary>
    public static bool KeepsTheOrder(ITypeSymbol? type) =>
        type is IArrayTypeSymbol
        || (type is INamedTypeSymbol { Name: "Span" or "ReadOnlySpan", ContainingNamespace: { Name: "System" } system }
            && system.ContainingNamespace.IsGlobalNamespace)
        || (type is INamedTypeSymbol
            {
                Name: "List" or "IEnumerable" or "IReadOnlyList" or "IReadOnlyCollection" or "IList" or "ICollection"
            } named
            && named.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic")
        || (type is INamedTypeSymbol { Name: "ArrayList" } untyped
            && untyped.ContainingNamespace?.ToDisplayString() == "System.Collections");

    /// <summary>
    ///     True for a method of a collection of the platform that looks for the
    ///     value that it gets, and does not keep that value. The name says it.
    ///     Each other method can keep its argument, as <c>Add</c> does.
    /// </summary>
    public static bool IsASearch(IMethodSymbol method) =>
        method.Name
            is "Contains"
            or "ContainsKey"
            or "ContainsValue"
            or "IndexOf"
            or "LastIndexOf"
            or "Remove"
            or "TryGetValue";

    public static bool IsLinqEnumerable(ISymbol? type) =>
        type is { Name: "Enumerable" } && type.ContainingNamespace?.ToDisplayString() == "System.Linq";

    private static bool IsLinqImmutableArray(ISymbol? type) =>
        type is { Name: "ImmutableArrayExtensions" } && type.ContainingNamespace?.ToDisplayString() == "System.Linq";

    /// <summary>
    ///     True for <c>IGrouping</c>, the element of a lookup. It has a key and
    ///     the values for that key.
    /// </summary>
    public static bool IsGrouping(ISymbol? type) =>
        type is { Name: "IGrouping" } && type.ContainingNamespace?.ToDisplayString() == "System.Linq";

    /// <summary>
    ///     True for a symbol of the platform: one in the <c>System</c> namespace,
    ///     or in a namespace in it.
    /// </summary>
    public static bool IsPlatform(ISymbol symbol)
    {
        INamespaceSymbol? space = symbol.ContainingNamespace;

        while (space is { ContainingNamespace.IsGlobalNamespace: false })
        {
            space = space.ContainingNamespace;
        }

        return IsSystem(space);
    }

    private static bool IsSystem(INamespaceSymbol? space) =>
        space is { Name: "System", ContainingNamespace.IsGlobalNamespace: true };

    /// <summary>
    ///     True for <c>Index</c> or <c>Range</c> of the platform. An index or a
    ///     range of such a type can call more than one member of a collection.
    /// </summary>
    public static bool IsIndexOrRange(ITypeSymbol? type) =>
        type is INamedTypeSymbol { Name: "Index" or "Range" } named && IsSystem(named.ContainingNamespace);

    /// <summary>
    ///     True for a type of the platform that only holds the values that its
    ///     constructor gets: <c>KeyValuePair</c>, <c>Tuple</c>, and
    ///     <c>DictionaryEntry</c>. Each value is in the property that has the name
    ///     of the parameter. Thus, the evaluator can keep a state for each part.
    /// </summary>
    public static bool HoldsParts(ITypeSymbol? type) =>
        type is INamedTypeSymbol { Name: "KeyValuePair" or "Tuple" or "DictionaryEntry" } named
        && (named.Name, named.ContainingNamespace?.ToDisplayString())
            is ("KeyValuePair", "System.Collections.Generic")
            or ("Tuple", "System")
            or ("DictionaryEntry", "System.Collections");

    /// <summary>
    ///     The property of a type from <see cref="HoldsParts" /> that holds the
    ///     value of a parameter. The parameter is one of the constructor, of
    ///     <c>Create</c>, or an <c>out</c> parameter of <c>Deconstruct</c>. The
    ///     names are the same, but for the case of the first letter.
    /// </summary>
    public static IPropertySymbol? PartFor(ITypeSymbol holder, IParameterSymbol parameter) =>
        holder.OriginalDefinition.GetMembers()
            .OfType<IPropertySymbol>()
            .FirstOrDefault(property =>
                string.Equals(a: property.Name, b: parameter.Name, comparisonType: StringComparison.OrdinalIgnoreCase));

    private static bool IsCollections(ISymbol? space) =>
        space?.ToDisplayString() is "System.Collections.Generic" or "System.Collections";

    /// <summary>True for the <c>Value</c> property of <c>System.Lazy</c>.</summary>
    public static bool IsLazyValue(IPropertySymbol property) =>
        property.Name == "Value" && IsLazy(property.ContainingType);

    /// <summary>
    ///     A method that runs a loop block. The public blocks are
    ///     <c>WithCaptures</c> and <c>WithoutCaptures</c> on a looper type. The
    ///     assemblies that build on Core use <c>WithCapturesImpl</c> and
    ///     <c>WithoutCapturesImpl</c> on <c>LoopedCell</c>, which are internal.
    /// </summary>
    public bool IsLoopBlock(IMethodSymbol method) =>
        IsLoopBlockName(method.Name)
        && this.IsSodaFlow(method.ContainingType)
        && method.Name switch
        {
            "WithCaptures" or "WithoutCaptures" =>
                LooperTypes.Contains(method.ContainingType.OriginalDefinition.Name),
            "WithCapturesImpl" or "WithoutCapturesImpl" =>
                method.ContainingType.OriginalDefinition.Name == "LoopedCell",
            _ => false
        };

    /// <summary>
    ///     True for each name that <see cref="IsLoopBlock" /> accepts. The name of
    ///     an invocation is in its syntax, thus this check needs no symbol.
    /// </summary>
    public static bool IsLoopBlockName(string name) =>
        name is "WithCaptures" or "WithoutCaptures" or "WithCapturesImpl" or "WithoutCapturesImpl";

    /// <summary>
    ///     The state that an expression has from its type alone. Only a
    ///     placeholder has a placeholder type, so the type says that the value is
    ///     pending.
    /// </summary>
    public LoopState StateOfType(ITypeSymbol? type) => this.StateOfType(type: type, depth: 0);

    private LoopState StateOfType(ITypeSymbol? type, int depth)
    {
        // An array of placeholders is pending as one value, as a list of them is.
        while (type is IArrayTypeSymbol array)
        {
            type = array.ElementType;
            depth++;
        }

        if (type is not INamedTypeSymbol named)
        {
            return LoopState.None;
        }

        if (this.IsSodaFlow(named))
        {
            string name = named.OriginalDefinition.Name;

            if (PendingPlaceholderTypes.Contains(name))
            {
                return LoopState.PendingPlaceholder;
            }

            return StreamPlaceholderTypes.Contains(name) ? LoopState.StreamPlaceholder : LoopState.None;
        }

        // One level into a collection type: a list of placeholders is pending as one value, which
        // is what a list Lift over it reads.
        return depth == 0
            ? named.TypeArguments.Aggregate(
                seed: LoopState.None,
                func: (state, argument) => state.Join(this.StateOfType(type: argument, depth: 1)))
            : LoopState.None;
    }

    /// <summary>The parameter that an argument binds to, by name or by position.</summary>
    public static IParameterSymbol? ParameterOf(IMethodSymbol callee, ArgumentSyntax argument, int position)
    {
        if (argument.NameColon != null)
        {
            string name = argument.NameColon.Name.Identifier.ValueText;

            return callee.Parameters.FirstOrDefault(parameter => parameter.Name == name);
        }

        if (position < callee.Parameters.Length)
        {
            return callee.Parameters[position];
        }

        return callee.Parameters.Length > 0 && callee.Parameters[callee.Parameters.Length - 1].IsParams
            ? callee.Parameters[callee.Parameters.Length - 1]
            : null;
    }

    public bool IsStreamType(ITypeSymbol? type) =>
        type is INamedTypeSymbol named && this.IsSodaFlow(named) && IsStreamName(named.OriginalDefinition.Name);

    public bool IsCellOrBehaviorType(ITypeSymbol? type) =>
        type is INamedTypeSymbol named
        && this.IsSodaFlow(named)
        && IsCellOrBehaviorName(named.OriginalDefinition.Name);

    public bool IsLazySampleType(ITypeSymbol? type) =>
        type is INamedTypeSymbol { OriginalDefinition.Name: "LazySample" } named && this.IsSodaFlow(named);

    /// <summary>
    ///     True for a method of reflection that runs a method or a constructor
    ///     that it finds at run time. These are <c>MethodBase.Invoke</c>,
    ///     <c>ConstructorInfo.Invoke</c>, and <c>Activator.CreateInstance</c>.
    /// </summary>
    public static bool IsReflectionCall(IMethodSymbol method) =>
        method switch
        {
            { Name: "Invoke", ContainingType: { Name: "MethodBase" or "ConstructorInfo" } type } =>
                type.ContainingNamespace.ToDisplayString() == "System.Reflection",
            { Name: "CreateInstance", ContainingType: { Name: "Activator" } type } =>
                type.ContainingNamespace.ToDisplayString() == "System",
            _ => false
        };

    /// <summary>
    ///     A type whose values can hold a pending read: a cell, a behavior, a
    ///     lazy sample, or a bindable.
    /// </summary>
    public bool IsCarrierType(ITypeSymbol? type) =>
        type is INamedTypeSymbol named
        && this.IsSodaFlow(named)
        && !IsStreamName(named.OriginalDefinition.Name)
        && named.SpecialType == SpecialType.None
        && !IsListenerName(named.OriginalDefinition.Name);

    /// <summary>
    ///     True for a type of a package with no graph, such as <c>Maybe</c>. A
    ///     method of the library that returns such a value, as <c>Lookup</c>
    ///     does, gives it the state of what the method reads.
    /// </summary>
    public static bool IsOfAPackageWithNoGraph(ITypeSymbol? type) =>
        PackagesWithNoGraph.Contains(type?.ContainingAssembly?.Name ?? string.Empty);

    /// <summary>
    ///     True for a bindable of the library, as a bindable action or a one-way
    ///     bindable is, or for a type that implements one. A bindable raises its
    ///     events in an action that it posts to its scheduler.
    /// </summary>
    public bool IsBindable(ITypeSymbol? type) =>
        type != null && (this.IsBindableInterface(type) || type.AllInterfaces.Any(this.IsBindableInterface));

    private bool IsBindableInterface(ITypeSymbol type) =>
        type.OriginalDefinition.Name == "IBindable" && this.IsSodaFlow(type);

    /// <summary>
    ///     True for a bindable action of the library, or for a type that
    ///     implements one. Its Dispose reads the enablement cell, and the Dispose of
    ///     a bindable value does not.
    /// </summary>
    public bool IsBindableAction(ITypeSymbol? type) =>
        type != null && (this.IsActionInterface(type) || type.AllInterfaces.Any(this.IsActionInterface));

    private bool IsActionInterface(ITypeSymbol type) =>
        type.OriginalDefinition.Name == "IBindableAction" && this.IsSodaFlow(type);

    /// <summary>
    ///     True for the group of disposables of the library. Its Dispose disposes
    ///     each object that its Add got, in order.
    /// </summary>
    public bool IsDisposableGroup(ITypeSymbol? type) =>
        type is { Name: "DisposableGroup" } && this.IsSodaFlow(type);

    private static bool IsStreamName(string name) =>
        name is "Stream" or "StreamSink" or "LoopedStream" or "CellStreamSink";

    private static bool IsCellOrBehaviorName(string name) =>
        name is "Cell"
            or "CellSink"
            or "LoopedCell"
            or "Behavior"
            or "BehaviorSink"
            or "LoopedBehavior";

    private static bool IsListenerName(string name) => name is "IListener";
}
