using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace SodaFlow.Analyzers;

/// <summary>
///     Finds three mistakes in the functions that code gives to the library: a
///     <c>Send</c> in a function that runs inside a transaction, an
///     <c>async</c> handler of <c>Listen</c>, and an <c>async</c> function of
///     <c>Transaction.Run</c>.
/// </summary>
/// <remarks>
///     Each rule looks at one call and at the function that it is in. It does
///     not follow a call into a different method. Thus, a <c>Send</c> in a
///     method that a handler calls gets no report.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
// ReSharper disable once InheritdocConsiderUsage - This class has its own summary, which says more than the base class does.
public sealed class CallbackAnalyzer : DiagnosticAnalyzer
{
    // The operators and listeners whose function runs in the drain of a transaction. A Send there throws. The combine
    // function of CreateSink is not here: it runs with the sends of the body, and a Send in it is correct. The
    // handler of ListenOn runs where its post function puts it.
    private static readonly ImmutableHashSet<string> RunsInATransaction =
        ImmutableHashSet.Create(
            "Listen",
            "ListenOnce",
            "Map",
            "Lift",
            "Filter",
            "Choose",
            "Snapshot",
            "SnapshotLatest",
            "Accum",
            "AccumLazy",
            "Collect",
            "CollectLazy",
            "Merge");

    // The types that declare those members for a stream, a cell, or a behavior. The Map and the Lift of a lazy sample
    // are in a different type: their function runs at the read of the sample.
    private static readonly ImmutableHashSet<string> OperatorTypes =
        ImmutableHashSet.Create("StreamExtensionMethods", "CellExtensionMethods", "BehaviorExtensionMethods");

    private static readonly ImmutableHashSet<string> SinkTypes =
        ImmutableHashSet.Create("StreamSinkExtensionMethods", "CellSinkExtensionMethods", "BehaviorSinkExtensionMethods");

    private static readonly ImmutableHashSet<string> ListenNames =
        ImmutableHashSet.Create("Listen", "ListenOnce", "ListenOn");

    private static readonly ImmutableHashSet<string> TransactionNames =
        ImmutableHashSet.Create("Run", "RunVoid", "Post", "OnStart");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            item1: Diagnostics.SendInACallback,
            item2: Diagnostics.AsyncListener,
            item3: Diagnostics.AsyncTransaction);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static start =>
        {
            SodaFlowSymbols symbols = new(start.Compilation);

            if (!symbols.HasLibrary)
            {
                return;
            }

            start.RegisterOperationAction(
                action: operation => AnalyzeCall(context: operation, symbols: symbols),
                OperationKind.Invocation);

            start.RegisterOperationAction(
                action: operation => AnalyzeMethodGroup(context: operation, symbols: symbols),
                OperationKind.MethodReference);

            start.RegisterOperationAction(
                action: operation =>
                    AnalyzeAsync(
                        context: operation,
                        function: ((IAnonymousFunctionOperation)operation.Operation).Symbol,
                        symbols: symbols),
                OperationKind.AnonymousFunction);
        });
    }

    private static void AnalyzeCall(OperationAnalysisContext context, SodaFlowSymbols symbols)
    {
        IInvocationOperation call = (IInvocationOperation)context.Operation;

        if (IsSend(method: call.TargetMethod, symbols: symbols))
        {
            ReportASend(context: context, function: FunctionOf(call), symbols: symbols);
        }
    }

    // A method group is a function also: s.Listen(other.Send), and s.Listen(this.SaveAsync).
    private static void AnalyzeMethodGroup(OperationAnalysisContext context, SodaFlowSymbols symbols)
    {
        IMethodReferenceOperation group = (IMethodReferenceOperation)context.Operation;

        if (IsSend(method: group.Method, symbols: symbols))
        {
            ReportASend(context: context, function: group, symbols: symbols);
        }

        AnalyzeAsync(context: context, function: group.Method, symbols: symbols);
    }

    private static void ReportASend(OperationAnalysisContext context, IOperation? function, SodaFlowSymbols symbols)
    {
        IMethodSymbol? taker = TakerOf(function: function, symbols: symbols);

        // Transaction.Run in a callback joins the open transaction, and runs its function at once.
        while (taker is { Name: "Run" or "RunVoid", ContainingType.Name: "Transaction" })
        {
            function = FunctionOf(function);
            taker = TakerOf(function: function, symbols: symbols);
        }

        if (taker != null
            && RunsInATransaction.Contains(taker.Name)
            && OperatorTypes.Contains(taker.ContainingType.Name))
        {
            context.ReportDiagnostic(
                Diagnostic.Create(
                    descriptor: Diagnostics.SendInACallback,
                    location: context.Operation.Syntax.GetLocation(),
                    messageArgs: taker.Name));
        }
    }

    // The compiler knows that a method is async only for code of this compilation.
    private static void AnalyzeAsync(OperationAnalysisContext context, IMethodSymbol function, SodaFlowSymbols symbols)
    {
        if (!function.IsAsync || TakerOf(function: context.Operation, symbols: symbols) is not { } taker)
        {
            return;
        }

        DiagnosticDescriptor? descriptor =
            taker.ContainingType.Name == "Transaction" && TransactionNames.Contains(taker.Name)
                ? Diagnostics.AsyncTransaction
                : OperatorTypes.Contains(taker.ContainingType.Name) && ListenNames.Contains(taker.Name)
                    ? Diagnostics.AsyncListener
                    : null;

        if (descriptor != null)
        {
            context.ReportDiagnostic(
                Diagnostic.Create(
                    descriptor: descriptor,
                    location: context.Operation.Syntax.GetLocation(),
                    messageArgs: taker.Name));
        }
    }

    private static bool IsSend(ISymbol method, SodaFlowSymbols symbols) =>
        method.Name == "Send" && SinkTypes.Contains(method.ContainingType.Name) && symbols.IsSodaFlow(method);

    // The lambda or the local function around the operation. Null for the code of the member itself.
    private static IOperation? FunctionOf(IOperation? operation)
    {
        IOperation? function = operation?.Parent;

        while (function is not (null or IAnonymousFunctionOperation or ILocalFunctionOperation))
        {
            function = function.Parent;
        }

        return function;
    }

    // The method of the library that gets the function as an argument. Null when the function goes to a different place.
    private static IMethodSymbol? TakerOf(IOperation? function, SodaFlowSymbols symbols)
    {
        IOperation? use = function?.Parent;

        while (use is IDelegateCreationOperation or IConversionOperation)
        {
            use = use.Parent;
        }

        return use is IArgumentOperation { Parent: IInvocationOperation { TargetMethod: var taker } }
               && symbols.IsSodaFlow(taker)
            ? taker
            : null;
    }
}
