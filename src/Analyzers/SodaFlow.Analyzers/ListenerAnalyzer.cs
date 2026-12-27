using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SodaFlow.Analyzers;

/// <summary>
///     Finds each call to <c>Listen</c>, <c>ListenOnce</c>, or <c>ListenOn</c>
///     of the library whose listener nothing keeps. It also finds each call
///     that returns the status of a pipeline, whose status nothing keeps: an
///     <c>AsyncMapStatus</c> of <c>MapAsync</c>, or an
///     <c>AsyncListenStatus</c> of <c>ListenAsync</c>.
/// </summary>
/// <remarks>
///     <para>
///         The listener of such a call holds the handler, and the stream holds the
///         listener only through a weak reference. Thus, when nothing holds the
///         listener, a garbage collection can stop it, and nothing says so. The
///         status of a pipeline holds the pipeline in the same way.
///     </para>
///     <para>
///         The rule finds a pipeline by the type of the result, and not by the
///         name of the method. Thus, it also finds the functions of the F# library
///         when C# code calls them.
///     </para>
///     <para>
///         A method such as <c>Transaction.Run</c> gives back what its function
///         returns. For a lambda, the rule reads each result. It reports the call when a
///         result is a new listener or a new status. A result that the code puts
///         in a field, or that a group holds, is not a report.
///     </para>
///     <para>
///         A <c>DisposableGroup</c> holds what the code adds to it, only while
///         something holds the group. The rule reports a new group when the code
///         adds a new listener or status to it and does nothing else with it.
///     </para>
///     <para>
///         The rule reports a call whose result the code drops: a statement of the
///         call alone, or a discard. It also reports a call whose result goes into a
///         local that no later code reads. The flow analysis of the compiler says
///         which code can read the value. A local that a lambda or a local function
///         captures counts as read, because the function can read it at a later
///         time. A <c>using</c> declaration or statement disposes the listener at the
///         end of its block, thus it holds the listener until then. The rule does not report a field, a return, an argument, or an
///         element. It does not see an owner that nothing holds, such as an object
///         whose field has the listener.
///     </para>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
// ReSharper disable once InheritdocConsiderUsage - This class has its own summary, which says more than the base class does.
public sealed class ListenerAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    ///     The key of the property of a report that tells what the call returns.
    ///     The code fixes read it.
    /// </summary>
    internal const string HeldKey = "Held";

    // The value of HeldKey for a listener.
    private const string Listener = "listener";

    /// <summary>The value of <see cref="HeldKey" /> for the status of a pipeline.</summary>
    internal const string Status = "status";

    // The value of HeldKey for a group of listeners. No code fix is for it.
    private const string Group = "group";

    private const string GroupMetadataName = "SodaFlow.Bindable.ObjectModel.DisposableGroup";

    // The base types of the status of a pipeline: AsyncMapStatus of MapAsync, and AsyncListenStatus
    // of ListenAsync. The two types have no relation to each other.
    private static readonly ImmutableArray<string> StatusMetadataNames =
        ImmutableArray.Create(item1: "SodaFlow.Async.AsyncMapStatus", item2: "SodaFlow.Async.AsyncListenStatus");

    private static readonly ImmutableHashSet<string> ListenNames = ImmutableHashSet.Create("Listen", "ListenOnce", "ListenOn");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Diagnostics.DroppedListener);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static start =>
        {
            SodaFlowSymbols symbols = new(start.Compilation);

            // Code that does not reference the library has no listener.
            if (!symbols.HasLibrary)
            {
                return;
            }

            // The status types, when the compilation references the async library. A type of the same name in
            // other code is not a status, and it does not hide the status.
            ImmutableArray<INamedTypeSymbol> statuses =
                StatusMetadataNames
                    .Select(name => start.Compilation.GetTypesByMetadataName(name).FirstOrDefault(symbols.IsSodaFlow))
                    .OfType<INamedTypeSymbol>()
                    .ToImmutableArray();

            start.RegisterOperationAction(
                action: operation => AnalyzeCall(context: operation, symbols: symbols, statuses: statuses),
                OperationKind.Invocation);

            if (start.Compilation.GetTypesByMetadataName(GroupMetadataName).FirstOrDefault(symbols.IsSodaFlow) is
                { } group)
            {
                start.RegisterOperationAction(
                    action: operation =>
                        AnalyzeGroup(context: operation, group: group, symbols: symbols, statuses: statuses),
                    OperationKind.ObjectCreation);
            }
        });
    }

    private static void AnalyzeCall(
        OperationAnalysisContext context,
        SodaFlowSymbols symbols,
        ImmutableArray<INamedTypeSymbol> statuses)
    {
        IInvocationOperation call = (IInvocationOperation)context.Operation;
        IMethodSymbol method = call.TargetMethod;

        if (!IsPublic(method: method, symbols: symbols)
            || Held(call: call, symbols: symbols, statuses: statuses) is not { } held
            || !IsDropped(call))
        {
            return;
        }

        context.ReportDiagnostic(
            Diagnostic.Create(
                descriptor: Diagnostics.DroppedListener,
                location: NameOf(call.Syntax),
                properties: ImmutableDictionary<string, string?>.Empty.Add(key: HeldKey, value: held),
                messageArgs: [method.Name, held, held == Status ? "its pipeline" : "it"]));
    }

    // Reports a new group that only takes listeners. The code calls Add of the group and does nothing else with it,
    // thus nothing holds the group. An Add gives back its argument, thus the code can hold one listener and not the
    // group. The report needs an Add of a new listener whose result the code drops.
    private static void AnalyzeGroup(
        OperationAnalysisContext context,
        ISymbol group,
        SodaFlowSymbols symbols,
        ImmutableArray<INamedTypeSymbol> statuses)
    {
        IObjectCreationOperation creation = (IObjectCreationOperation)context.Operation;

        if (!SymbolEqualityComparer.Default.Equals(x: creation.Type, y: group)
            || AddsTo(creation)
                .Where(IsDropped)
                .Select(add => MadeArgument(add: add, symbols: symbols, statuses: statuses))
                .FirstOrDefault(static held => held != null) is not { } dropped)
        {
            return;
        }

        context.ReportDiagnostic(
            Diagnostic.Create(
                descriptor: Diagnostics.DroppedListener,
                location: creation.Syntax.GetLocation(),
                properties: ImmutableDictionary<string, string?>.Empty.Add(key: HeldKey, value: Group),
                messageArgs: ["new DisposableGroup", Group, $"each {dropped} in it"]));
    }

    // Each call of Add of the new group. Empty when the code does something else with the group, which can hold it. A
    // function that uses the local can run later, thus it holds the group also.
    private static IReadOnlyList<IInvocationOperation> AddsTo(IOperation creation)
    {
        IOperation value = creation;

        while (value.Parent is IConversionOperation { IsImplicit: true } conversion)
        {
            value = conversion;
        }

        if (AddOf(value) is { } only)
        {
            return [only];
        }

        if (value.Parent is not IVariableInitializerOperation
            {
                Parent: IVariableDeclaratorOperation
                {
                    Symbol: var local,
                    Parent.Parent: IVariableDeclarationGroupOperation { Syntax: LocalDeclarationStatementSyntax declaration }
                }
            }
            || declaration.UsingKeyword.IsKind(SyntaxKind.UsingKeyword))
        {
            return [];
        }

        IOperation root = creation;

        while (root.Parent != null)
        {
            root = root.Parent;
        }

        IOperation? function = FunctionOf(creation);

        // Null for each use of the local that is not such an Add.
        IInvocationOperation?[] uses =
        [
            .. root.Descendants()
                .OfType<ILocalReferenceOperation>()
                .Where(reference => SymbolEqualityComparer.Default.Equals(x: reference.Local, y: local))
                .Select(reference => FunctionOf(reference) == function ? AddOf(reference) : null)
        ];

        return uses.Contains(null) ? [] : [.. uses.OfType<IInvocationOperation>()];
    }

    // The call of Add of the group whose receiver is the value.
    private static IInvocationOperation? AddOf(IOperation value) =>
        value.Parent is IInvocationOperation { TargetMethod.Name: "Add" } call && call.Instance == value ? call : null;

    // What the argument of the Add makes. Null for a value that the code had before.
    private static string? MadeArgument(
        IInvocationOperation add,
        SodaFlowSymbols symbols,
        ImmutableArray<INamedTypeSymbol> statuses) =>
        add.Arguments.Length == 1
        && IsMade(value: add.Arguments[0].Value, function: null, symbols: symbols, statuses: statuses)
        && Unwrap(add.Arguments[0].Value).Type is { } type
            ? HeldType(type: type, symbols: symbols, statuses: statuses)
            : null;

    // What the call returns that something must hold: a listener, the status of a pipeline, or
    // nothing that the rule knows. The method is a public method of the library.
    private static string? Held(
        IInvocationOperation call,
        SodaFlowSymbols symbols,
        ImmutableArray<INamedTypeSymbol> statuses)
    {
        IMethodSymbol method = call.TargetMethod;

        if (ListenNames.Contains(method.Name))
        {
            return Listener;
        }

        if (HeldType(type: method.ReturnType, symbols: symbols, statuses: statuses) is not { } held
            || GivesBackWhatItTakes(method))
        {
            return null;
        }

        IMethodSymbol definition = (method.ReducedFrom ?? method).OriginalDefinition;

        // A method whose own type says what it returns. Append makes a listener of two listeners, and the rule does
        // not know it.
        if (definition.ReturnType is not ITypeParameterSymbol)
        {
            return held == Status ? held : null;
        }

        return FunctionMakesIt(call: call, definition: definition, symbols: symbols, statuses: statuses) switch
        {
            true => held,
            false => null,

            // The rule cannot read the function. A status is then a new one, as in a method that returns a status.
            null => held == Status ? held : null
        };
    }

    // A value of the type is a listener, the status of a pipeline, or nothing that the rule knows.
    private static string? HeldType(
        ITypeSymbol type,
        SodaFlowSymbols symbols,
        ImmutableArray<INamedTypeSymbol> statuses) =>
        type is INamedTypeSymbol { Name: "IListener", TypeKind: TypeKind.Interface } && symbols.IsSodaFlow(type)
            ? Listener
            : IsStatus(returned: type, statuses: statuses)
                ? Status
                : null;

    // True when a function in the arguments makes the value that the call gives back, as in Transaction.Run(() =>
    // s.Listen(handler)). False when each result of each function is a value that the code already had, as in
    // Transaction.Run(() => group.Add(status)) and Transaction.Run(() => this.status = ...). Null when an argument is a
    // method group or a delegate from a different place.
    private static bool? FunctionMakesIt(
        IInvocationOperation call,
        IMethodSymbol definition,
        SodaFlowSymbols symbols,
        ImmutableArray<INamedTypeSymbol> statuses)
    {
        bool? makes = null;

        foreach (IArgumentOperation argument in call.Arguments)
        {
            if (argument.Parameter?.OriginalDefinition.Type is not INamedTypeSymbol
                {
                    DelegateInvokeMethod.ReturnType: { } returned
                }
                || !Holds(type: returned, value: definition.ReturnType))
            {
                continue;
            }

            if (Unwrap(argument.Value) is not IDelegateCreationOperation { Target: IAnonymousFunctionOperation function })
            {
                return null;
            }

            if (Results(function)
                .Any(result => IsMade(value: result, function: function, symbols: symbols, statuses: statuses)))
            {
                return true;
            }

            makes = false;
        }

        return makes;
    }

    // The values that the function returns, but not those of a function in it.
    private static IEnumerable<IOperation> Results(IAnonymousFunctionOperation function) =>
        function.Body.Descendants()
            .OfType<IReturnOperation>()
            .Where(result => FunctionOf(result) == function)
            .Select(static result => result.ReturnedValue)
            .OfType<IOperation>();

    private static IOperation? FunctionOf(IOperation operation)
    {
        IOperation? function = operation.Parent;

        while (function is not (null or IAnonymousFunctionOperation or ILocalFunctionOperation))
        {
            function = function.Parent;
        }

        return function;
    }

    // True when the value is the result of a call that makes a listener or a status, on one path or more. A local
    // that only takes that result and gives it back holds nothing.
    private static bool IsMade(
        IOperation value,
        IAnonymousFunctionOperation? function,
        SodaFlowSymbols symbols,
        ImmutableArray<INamedTypeSymbol> statuses) =>
        Unwrap(value) switch
        {
            IInvocationOperation call =>
                IsPublic(method: call.TargetMethod, symbols: symbols)
                && Held(call: call, symbols: symbols, statuses: statuses) != null,
            IConditionalAccessOperation access =>
                IsMade(value: access.WhenNotNull, function: function, symbols: symbols, statuses: statuses),
            IConditionalOperation { WhenFalse: { } whenFalse } choice =>
                IsMade(value: choice.WhenTrue, function: function, symbols: symbols, statuses: statuses)
                || IsMade(value: whenFalse, function: function, symbols: symbols, statuses: statuses),
            ICoalesceOperation choice =>
                IsMade(value: choice.Value, function: function, symbols: symbols, statuses: statuses)
                || IsMade(value: choice.WhenNull, function: function, symbols: symbols, statuses: statuses),
            ISwitchExpressionOperation choice =>
                choice.Arms.Any(arm =>
                    IsMade(value: arm.Value, function: function, symbols: symbols, statuses: statuses)),
            ILocalReferenceOperation { Local: var local } when function != null =>
                IsOnlyReturned(local: local, function: function)
                && function.Body.Descendants()
                    .OfType<IVariableDeclaratorOperation>()
                    .FirstOrDefault(declarator => SymbolEqualityComparer.Default.Equals(x: declarator.Symbol, y: local))
                    ?.GetVariableInitializer() is { Value: var initial }
                && IsMade(value: initial, function: null, symbols: symbols, statuses: statuses),
            _ => false
        };

    // True when the only use of the local is that the function returns it.
    private static bool IsOnlyReturned(ISymbol local, IAnonymousFunctionOperation function) =>
        function.Body.Descendants()
            .OfType<ILocalReferenceOperation>()
            .Where(reference => SymbolEqualityComparer.Default.Equals(x: reference.Local, y: local))
            .All(reference =>
            {
                IOperation? use = reference.Parent;

                while (use is IConversionOperation { IsImplicit: true })
                {
                    use = use.Parent;
                }

                return use is IReturnOperation && FunctionOf(use) == function;
            });

    private static IOperation Unwrap(IOperation value)
    {
        while (value is IConversionOperation { OperatorMethod: null } conversion)
        {
            value = conversion.Operand;
        }

        return value;
    }

    private static bool IsStatus(ITypeSymbol returned, ImmutableArray<INamedTypeSymbol> statuses)
    {
        if (statuses.IsEmpty)
        {
            return false;
        }

        for (ITypeSymbol? type = returned; type != null; type = type.BaseType)
        {
            if (type.OriginalDefinition is INamedTypeSymbol definition
                && statuses.Any(status => SymbolEqualityComparer.Default.Equals(x: status, y: definition)))
            {
                return true;
            }
        }

        return false;
    }

    // True for a generic method that gives back a value of a type parameter, and that takes that value in an
    // argument. Add of a group and Sample of a cell are such methods. The caller had the value before the
    // call, and the argument holds it. A function does not hold the value that it gives, thus Transaction.Run is not
    // such a method. The receiver of an extension method is an argument.
    private static bool GivesBackWhatItTakes(IMethodSymbol method) =>
        (method.ReducedFrom ?? method).OriginalDefinition is { ReturnType: ITypeParameterSymbol } definition
        && TakesWhatItGives(definition);

    // A method of its own, thus only a method that gives back a type parameter makes the closure.
    private static bool TakesWhatItGives(IMethodSymbol definition) =>
        definition.Parameters.Any(parameter => Holds(type: parameter.Type, value: definition.ReturnType));

    // True when a value of the type holds a value of the type parameter. The type is that parameter, or an
    // array of a type that holds it. It can also be a type other than a delegate, with a type argument that
    // holds it.
    private static bool Holds(ITypeSymbol type, ISymbol value) =>
        type switch
        {
            ITypeParameterSymbol parameter => SymbolEqualityComparer.Default.Equals(x: parameter, y: value),
            IArrayTypeSymbol array => Holds(type: array.ElementType, value: value),
            INamedTypeSymbol { TypeKind: not TypeKind.Delegate } named =>
                named.TypeArguments.Any(argument => Holds(type: argument, value: value)),
            _ => false
        };

    // A public method of the library. Core has internal methods with the same names, which link
    // the operators of a graph, and whose results the library keeps in its own way. Core of the
    // async library has internal methods that return a status, which its public methods return.
    private static bool IsPublic(ISymbol method, SodaFlowSymbols symbols) =>
        symbols.IsSodaFlow(method)
        && method.DeclaredAccessibility == Accessibility.Public
        && method.ContainingType.DeclaredAccessibility == Accessibility.Public;

    // True when nothing keeps the result of the call. The use of the result is the operation above
    // the call, past an implicit conversion and a conditional access.
    private static bool IsDropped(IOperation call)
    {
        IOperation result = call;
        IOperation? use = call.Parent;

        while (use is IConversionOperation { IsImplicit: true }
               || (use is IConditionalAccessOperation access && ReferenceEquals(objA: access.WhenNotNull, objB: result)))
        {
            result = use;
            use = use.Parent;
        }

        return use switch
        {
            IExpressionStatementOperation => true,
            ISimpleAssignmentOperation { Target: IDiscardOperation } => true,
            ISimpleAssignmentOperation { Target: ILocalReferenceOperation target, Parent: IExpressionStatementOperation statement } =>
                IsNotReadLater(local: target.Local, statement: statement.Syntax, call: call),
            IVariableInitializerOperation { Parent: IVariableDeclaratorOperation declarator } =>
                declarator.Parent?.Parent is IVariableDeclarationGroupOperation { Syntax: LocalDeclarationStatementSyntax declaration }
                && !declaration.UsingKeyword.IsKind(SyntaxKind.UsingKeyword)
                && IsNotReadLater(local: declarator.Symbol, statement: declaration, call: call),
            _ => false
        };
    }

    // True when no code after the statement can read the value that the statement puts in the
    // local, and no function captures the local. The statement is the region of the flow analysis.
    // An assignment in the body of an expression lambda is not a statement, thus it gives false.
    // Its local is a capture of that lambda.
    private static bool IsNotReadLater(ISymbol local, SyntaxNode statement, IOperation call)
    {
        if (statement is not StatementSyntax region || call.SemanticModel?.AnalyzeDataFlow(region) is not { Succeeded: true } flow)
        {
            return false;
        }

        return !flow.DataFlowsOut.Contains(local) && !flow.ReadInside.Contains(local) && !IsCaptured(local: local, call: call);
    }

    // A function captures a local when it reads or writes the local, and the declaration of the
    // local is outside it. The function can run after the statement, thus each capture counts as a
    // read.
    private static bool IsCaptured(ISymbol local, IOperation call)
    {
        IOperation root = call;

        while (root.Parent != null)
        {
            root = root.Parent;
        }

        SyntaxReference? declared = local.DeclaringSyntaxReferences.FirstOrDefault();

        return root.Descendants()
            .Where(static operation => operation is IAnonymousFunctionOperation or ILocalFunctionOperation)
            .Where(function => declared == null || !function.Syntax.Span.Contains(declared.Span))
            .Any(function =>
                function.Descendants()
                    .OfType<ILocalReferenceOperation>()
                    .Any(reference => SymbolEqualityComparer.Default.Equals(x: reference.Local, y: local)));
    }

    // The name of the method in the call, so that the report marks only the name. Code of a consumer
    // calls an extension method through a member access or a conditional access. The call itself is
    // the place for each other form.
    private static Location NameOf(SyntaxNode call) =>
        (call is InvocationExpressionSyntax { Expression: var callee }
            ? (callee as MemberAccessExpressionSyntax)?.Name ?? (callee as MemberBindingExpressionSyntax)?.Name ?? call
            : call)
        .GetLocation();
}
