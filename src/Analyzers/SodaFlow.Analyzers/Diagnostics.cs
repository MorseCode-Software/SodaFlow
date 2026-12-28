using Microsoft.CodeAnalysis;

namespace SodaFlow.Analyzers;

/// <summary>
///     The diagnostics that <see cref="LoopReadAnalyzer" />,
///     <see cref="ListenerAnalyzer" />, and <see cref="CallbackAnalyzer" />
///     report.
/// </summary>
internal static class Diagnostics
{
    private const string Category = "SodaFlow.Loops";

    private const string ListenersCategory = "SodaFlow.Listeners";

    private const string CallbacksCategory = "SodaFlow.Callbacks";

    // The sections of the published pages that describe the rules. An IDE opens the page from the id of a report.
    private const string LoopRulesPage = "https://morsecode-software.github.io/SodaFlow/docs/loops.html#the-rules";

    private const string ListenersPage =
        "https://morsecode-software.github.io/SodaFlow/docs/lifetimes.html#the-mistake-that-fails-silently";

    private const string CallbacksPage =
        "https://morsecode-software.github.io/SodaFlow/docs/transactions.html#what-the-analyzer-reports-in-a-function";

    public static readonly DiagnosticDescriptor ReadBeforeClose =
        new(
            id: "SF1001",
            title: "A looped value is read before its loop closes",
            messageFormat:
            "'{0}' reads the current value of looped value '{1}' before the loop closes, which throws at run time. "
            + "Use SampleLazy, or move the read into a callback.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: LoopRulesPage);

    public static readonly DiagnosticDescriptor LinkedClose =
        new(
            id: "SF1002",
            title: "A loop closes with a value that is linked to its own placeholder",
            messageFormat:
            "The definition of loop '{0}' is linked to '{0}' with no sampled hold and no Operational.Defer between "
            + "them. That is a dependency cycle. It throws DependencyCycleException at the close, or later when a "
            + "switch selects the loop.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: LoopRulesPage);

    public static readonly DiagnosticDescriptor Escape =
        new(
            id: "SF1003",
            title: "A looped value leaves the library before its loop closes",
            messageFormat:
            "Looped value '{0}' is passed to '{1}', which the analyzer cannot see into. Write AsCell() or "
            + "AsBehavior() at the argument to say that the callee does not read it before the loop closes.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Info,
            isEnabledByDefault: true,
            helpLinkUri: LoopRulesPage);

    public static readonly DiagnosticDescriptor UndecidedRun =
        new(
            id: "SF1007",
            title: "A run in a callee can read a looped value before its loop closes",
            messageFormat:
            "'{0}' can read looped value '{1}' before the loop closes. A callee makes this read only when a condition "
            + "is true, and the analyzer does not know the value of that condition. When the condition is true, the "
            + "read throws at run time.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Info,
            isEnabledByDefault: true,
            helpLinkUri: LoopRulesPage);

    public static readonly DiagnosticDescriptor MemberReadInCallee =
        new(
            id: "SF1005",
            title: "A member built from a looped value is read before its loop closes",
            messageFormat:
            "'{0}' reads '{1}', which was built from looped value '{2}', before the loop closes. The read throws at run time.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: LoopRulesPage);

    public static readonly DiagnosticDescriptor PendingClose =
        new(
            id: "SF1006",
            title: "A loop closes with a value whose initial value reads its own placeholder",
            messageFormat:
            "The initial value of the definition of loop '{0}' reads '{0}', so the loop reads itself at the close. "
            + "The close throws at run time.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: LoopRulesPage);

    public static readonly DiagnosticDescriptor ReadInCallee =
        new(
            id: "SF1004",
            title: "A callee reads a looped value before its loop closes",
            messageFormat:
            "'{0}' samples its parameter '{1}'. Looped value '{2}' is passed to it before the loop closes.",
            category: Category,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: LoopRulesPage);

    public static readonly DiagnosticDescriptor SendInACallback =
        new(
            id: "SF2002",
            title: "Send is in a function that runs inside a transaction",
            messageFormat:
            "The function of '{0}' runs inside a transaction, and Send throws there at run time. Put the Send in "
            + "Transaction.Post, or compute the value in the graph.",
            category: CallbacksCategory,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: CallbacksPage);

    // SF2003 and SF2004 are warnings although code that they find can be correct: a handler can catch each exception,
    // and a function can send only before its first await. An info shows only in the editor, thus a user can miss the
    // mistake. Correct code suppresses the rule.
    public static readonly DiagnosticDescriptor AsyncListener =
        new(
            id: "SF2003",
            title: "The handler of a listener is an async function",
            messageFormat:
            "Nothing waits for the async handler of '{0}'. An exception after its first await stops the process. Use "
            + "ListenAsync of SodaFlow.Async.",
            category: CallbacksCategory,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: CallbacksPage);

    public static readonly DiagnosticDescriptor AsyncTransaction =
        new(
            id: "SF2004",
            title: "The function of a transaction is an async function",
            messageFormat:
            "The transaction of '{0}' ends at the first await of this async function. The code after that await runs "
            + "outside the transaction.",
            category: CallbacksCategory,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: CallbacksPage);

    public static readonly DiagnosticDescriptor DroppedListener =
        new(
            id: "SF2001",
            title: "Nothing holds the listener of Listen, ListenOnce, or ListenOn, or the status of MapAsync or ListenAsync",
            messageFormat:
            "Nothing holds the {1} that '{0}' returns, thus a garbage collection can stop {2} with no message. "
            + "Keep it in a field, or in a local that later code reads.",
            category: ListenersCategory,
            defaultSeverity: DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            helpLinkUri: ListenersPage);
}
