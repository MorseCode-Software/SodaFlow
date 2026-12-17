using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Analyzers.Tests;

/// <summary>
///     Checks that the walk of a loop stops soon for a chain of objects. Each
///     turn puts the object of the turn before into a new object, as a linked
///     list does. The shape of such a state does not repeat, because each read
///     adds a level.
/// </summary>
/// <remarks>
///     Before the state had a limit of levels, the walk of these blocks took
///     seconds or did not stop. A deep walk can also overflow the stack, and
///     that stops the compiler. Thus, each test has a limit of time, and the
///     rules that the block must get. The analysis runs on a thread with a
///     small stack, so that a deep walk fails on each computer.
/// </remarks>
[NotInParallel]
internal sealed class LoopConvergenceTests
{
    // The most time that the analysis of one block can take. A block with no loop takes about a
    // tenth of this on a slow computer.
    private static readonly TimeSpan MostTime = TimeSpan.FromSeconds(3);

    // The size of the stack of the thread that runs the analysis. The default stack of a thread on
    // Windows is 1 MB.
    private const int SmallStack = 256 * 1024;

    // The types that the blocks build. The tests replace BODY with the code of the block.
    private const string Source =
        """
        using System.Collections.Generic;
        using System.Linq;
        using SodaFlow;

        public sealed class Node
        {
            public Cell<int>? C;

            public Node? Next;
        }

        public sealed class Row(Row? previous, Cell<int> c)
        {
            public Row? Previous { get; } = previous;

            public Cell<int> C { get; } = c;
        }

        public sealed class CNode(Cell<int> c, CNode? next)
        {
            public Cell<int> C { get; } = c;

            public CNode? Next { get; } = next;
        }

        public sealed record RNode(Cell<int> C, RNode? Next);

        public static class Lists
        {
            private static readonly StreamSink<int> S = Stream.CreateSink<int>();

            private static readonly int[] Keys = [1, 2, 3];

            public static Cell<int> Grow() => Cell.Loop<int>().WithoutCaptures(l => { BODY });

            private static Node Push(Node? head, Cell<int> c) => new() { C = c, Next = head };
        }
        """;

    /// <summary>
    ///     A block whose loop builds a chain of objects gets its rules in a
    ///     short time.
    /// </summary>
    /// <param name="body">The code of the block.</param>
    /// <param name="rules">The rules that the analyzer must report, with a comma between two.</param>
    [Test]
    // A control with no loop.
    [Arguments("Node head = new() { C = l }; return S.Hold(0);", "")]
    [Arguments("Node? head = null; for (int i = 0; i < 3; i++) { head = new Node { C = l, Next = head }; } return S.Hold(0);", "")]
    [Arguments("Node? head = null; for (int i = 0; i < 3; i++) { head = new Node { C = Cell.Constant(1), Next = head }; } return S.Hold(0);", "")]
    [Arguments("Node? head = null; foreach (int k in Keys) { head = new Node { C = l.Map(v => v + k), Next = head }; } return S.Hold(0);", "")]
    [Arguments("Node? head = null; int i = 0; while (i < 3) { head = new Node { C = l, Next = head }; i++; } return S.Hold(0);", "")]
    [Arguments("Node? head = null; for (int i = 0; i < 3; i++) { head = new Node { Next = head }; head.C = l; } return S.Hold(0);", "")]
    [Arguments("Node? head = null; for (int i = 0; i < 3; i++) { head = Push(head, l); } return S.Hold(0);", "")]
    [Arguments("Row? previous = null; foreach (int k in Keys) { previous = new Row(previous, Cell.Constant(k)); } return S.Hold(0);", "")]
    [Arguments("Row? previous = null; foreach (int k in Keys) { previous = new Row(previous, l.Map(v => v + k)); } return S.Hold(0);", "")]
    [Arguments("List<Row> rows = []; foreach (int k in Keys) { rows.Add(new Row(rows.LastOrDefault(), l.Map(v => v + k))); } return S.Hold(0);", "")]
    [Arguments("CNode? head = null; for (int i = 0; i < 3; i++) { head = new CNode(l, head); } return S.Hold(0);", "")]
    [Arguments("RNode? head = null; for (int i = 0; i < 3; i++) { head = new RNode(l, head); } return S.Hold(0);", "")]
    [Arguments("Node? head = null; int i = 0; while (i++ < 3) { head = new Node { C = l, Next = head }; } return S.Hold(0);", "")]
    [Arguments("Node head = new Node { C = l }; for (int i = 0; i < 3; i++) { Node n = new Node(); n.C = l; n.Next = head; head = n; } return S.Hold(0);", "")]
    [Arguments("object t = l; for (int i = 0; i < 3; i++) { t = (t, l); } return S.Hold(0);", "")]
    [Arguments("Row? previous = null; foreach (int k in Keys) { previous = new Row(previous, l); } return S.Hold(0);", "")]
    // The read of the first object after the loop gets the placeholder.
    [Arguments("Node? head = null; for (int i = 0; i < 12; i++) { head = new Node { C = l, Next = head }; } return S.Hold(head!.C!.Sample());", "SF1001")]
    // The read of an object below the limit of levels gets the placeholder also.
    [Arguments("Node? head = null; for (int i = 0; i < 12; i++) { head = new Node { C = l, Next = head }; } return S.Hold(head!.Next!.Next!.Next!.Next!.Next!.Next!.Next!.Next!.Next!.Next!.C!.Sample());", "SF1001")]
    // A control: the cell of each object is a constant, and a deep read gets no report.
    [Arguments("Node? head = null; for (int i = 0; i < 12; i++) { head = new Node { C = Cell.Constant(i), Next = head }; } Node? deep = head!.Next!.Next!.Next!.Next!.Next!.Next!.Next!.Next!.Next!.Next; return S.Hold(deep!.C!.Sample());", "")]
    public async Task ALoopThatBuildsAChainStopsSoon(string body, string rules)
    {
        CSharpCompilation compilation =
            AnalyzerHarness.Compile(
                source: Source.Replace(oldValue: "BODY", newValue: body, comparisonType: StringComparison.Ordinal),
                libraries: [typeof(Cell<>).Assembly, typeof(CellExtensionMethods).Assembly],
                assemblyName: "Chains");

        Stopwatch watch = Stopwatch.StartNew();

        IReadOnlyList<Diagnostic> diagnostics = AnalyzeOnASmallStack(compilation);

        watch.Stop();

        await Assert.That(watch.Elapsed).IsLessThan(MostTime);

        await Assert.That(diagnostics.Select(static diagnostic => diagnostic.Id))
            .IsEquivalentTo(rules.Split(separator: ',', options: StringSplitOptions.RemoveEmptyEntries));
    }

    // Runs the analysis of each loop block on a thread with a small stack. A walk that goes too
    // deep thus stops the test process, also on a computer whose threads have large stacks.
    private static List<Diagnostic> AnalyzeOnASmallStack(CSharpCompilation compilation)
    {
        SodaFlowSymbols symbols = new(compilation);
        List<Diagnostic> found = [];
        ExceptionDispatchInfo? failure = null;

        Thread thread =
            new(
                start: () =>
                {
                    try
                    {
                        foreach (SyntaxTree tree in compilation.SyntaxTrees)
                        {
                            SemanticModel model = compilation.GetSemanticModel(tree);

                            foreach (InvocationExpressionSyntax invocation in
                                     tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                            {
                                LoopReadAnalyzer.AnalyzeLoopBlock(
                                    invocation: invocation,
                                    model: model,
                                    symbols: symbols,
                                    report: found.Add,
                                    cancellation: CancellationToken.None);
                            }
                        }
                    }
                    catch (Exception exception)
                    {
                        failure = ExceptionDispatchInfo.Capture(exception);
                    }
                },
                maxStackSize: SmallStack);

        thread.Start();
        thread.Join();
        failure?.Throw();

        return found;
    }
}
