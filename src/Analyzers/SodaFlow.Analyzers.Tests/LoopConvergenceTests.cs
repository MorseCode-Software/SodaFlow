using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SodaFlow.Functional;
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
///     that stops the compiler. Thus, each test counts the reads of the loops,
///     and checks the rules that the block must get. A count does not change
///     with the load of the computer, as a time does. The analysis runs on a
///     thread with a small stack, so that a deep walk fails on each computer.
/// </remarks>
[NotInParallel]
internal sealed class LoopConvergenceTests
{
    // The most reads again of a loop, for all the loops of one block that builds a chain. The limit
    // of levels in LoopState gives a chain the same shape after few reads, and then the reads stop.
    // Without that limit, a chain of Node objects stops only at the limit of height of LoopRegion,
    // after more than 60 reads.
    private const int MostReadsOfAChain = 20;

    // The most levels in the states after a read of a chain. These are the level of the local, and
    // the eight levels of objects that LoopState keeps. Without the limit of levels, each read adds
    // a level to a chain of Row objects. The limit of size of LoopRegion then stops the reads, before
    // the read count goes over its limit.
    private const int MostLevelsOfAChain = 9;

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

    // The types that the blocks of ALoopWhoseStatesGrowAtEachReadStopsAfterFewReads build.
    private const string GrowingSource =
        """
        using System.Collections.Generic;
        using System.Linq;
        using SodaFlow;
        using SodaFlow.Functional;

        public sealed class Row(Cell<Row?> previous, Cell<int> total)
        {
            public Cell<Row?> Previous { get; } = previous;

            public Cell<int> Total { get; } = total;
        }

        public sealed class MRow(Cell<Maybe<MRow>> previous, Cell<int> total)
        {
            public Cell<Maybe<MRow>> Previous { get; } = previous;

            public Cell<int> Total { get; } = total;
        }

        public sealed class LRow(Cell<IReadOnlyList<LRow>> earlier, Cell<int> total)
        {
            public Cell<IReadOnlyList<LRow>> Earlier { get; } = earlier;

            public Cell<int> Total { get; } = total;
        }

        public sealed class SRow(Stream<SRow?> previous, Cell<int> total)
        {
            public Stream<SRow?> Previous { get; } = previous;

            public Cell<int> Total { get; } = total;
        }

        public sealed class Holder
        {
            public Cell<Holder?>? Inner;

            public Cell<int>? C;
        }

        public sealed class ONode
        {
            public object? C;

            public object? Next;
        }

        public sealed class Tree2
        {
            public Tree2? A, B;

            public Cell<int>? C;
        }

        public sealed class Tree3
        {
            public Tree3? A, B, D;

            public Cell<int>? C;
        }

        public sealed class Tree4
        {
            public Tree4? A, B, D, E;

            public Cell<int>? C;
        }

        public sealed class Tree6
        {
            public Tree6? A, B, D, E, F, G;

            public Cell<int>? C;
        }

        public sealed class Tree8
        {
            public Tree8? A, B, D, E, F, G, H, I;

            public Cell<int>? C;
        }

        public static class Rows
        {
            private static readonly StreamSink<int> S = Stream.CreateSink<int>();

            private static readonly int[] Keys = [1, 2, 3];

            public static Cell<int> Build() => Cell.Loop<int>().WithoutCaptures(l => { BODY });
        }
        """;

    // The most reads again of a loop, for all the loops of one block. The walk reads each block up
    // to three times. Each of those reads stops each loop at the limit of LoopRegion, after a
    // number of reads that is the logarithm of that limit.
    private const int MostReads = 100;

    /// <summary>
    ///     A block whose loop builds a chain of objects gets its rules after few
    ///     reads of the loop. The states after the reads have few levels.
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

        using CancellationTokenSource stop = new();
        List<(int Size, int Height)> reads = [];

        IReadOnlyList<Diagnostic> diagnostics =
            AnalyzeOnASmallStack(
                compilation: compilation,
                readsALoopAgain: KeepsAndCancelsOverTheLimits(keep: reads.Add, stop: stop),
                cancellation: stop.Token);

        await Assert.That(reads.Count).IsLessThanOrEqualTo(MostReadsOfAChain);

        await Assert.That(reads.Select(static read => read.Height).DefaultIfEmpty().Max())
            .IsLessThanOrEqualTo(MostLevelsOfAChain);

        await Assert.That(diagnostics.Select(static diagnostic => diagnostic.Id))
            .IsEquivalentTo(rules.Split(separator: ',', options: StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    ///     A block whose loop makes the states larger at each read gets its
    ///     rules after few reads. The loop puts the object of a turn in a cell or
    ///     a stream that the object of the next turn holds. Or it puts the object
    ///     in each of several members of the next object.
    /// </summary>
    /// <remarks>
    ///     The test counts the reads and does not measure the time. The action
    ///     that gets each read again cancels the analysis after too many reads.
    ///     It also cancels the analysis when the states go over a limit of
    ///     LoopRegion. Thus, a walk with no limit fails soon, and does not run
    ///     for minutes.
    /// </remarks>
    /// <param name="body">The code of the block.</param>
    /// <param name="rules">The rules that the analyzer must report, with a comma between two.</param>
    [Test]
    // The cell of the next row holds the row of the turn.
    [Arguments("Cell<Row?> previous = Cell.Constant<Row?>(null); foreach (int key in Keys) { Row row = new(previous, l.Map(t => t + key)); previous = Cell.Constant<Row?>(row); } return S.Hold(0);", "")]
    [Arguments("Cell<Maybe<MRow>> previous = Cell.Constant<Maybe<MRow>>(Maybe.None); foreach (int key in Keys) { MRow row = new(previous, l.Map(t => t + key)); previous = Cell.Constant(Maybe.Some(row)); } return S.Hold(0);", "")]
    [Arguments("Cell<Row?> previous = Cell.Constant<Row?>(null); foreach (int key in Keys) { Row row = new(previous, Cell.Constant(key)); previous = Cell.Constant<Row?>(row); } return S.Hold(0);", "")]
    [Arguments("List<LRow> rows = []; foreach (int key in Keys) { rows.Add(new LRow(Cell.Constant<IReadOnlyList<LRow>>(rows.ToList()), l.Map(t => t + key))); } return S.Hold(0);", "")]
    [Arguments("Stream<SRow?> previous = Stream.Never<SRow?>(); foreach (int key in Keys) { SRow row = new(previous, l.Map(t => t + key)); previous = S.Map(_ => (SRow?)row); } return S.Hold(0);", "")]
    [Arguments("Cell<Row?> previous = Cell.Constant<Row?>(null); foreach (int key in Keys) { Row row = new(previous, l.Map(t => t + key)); previous = S.Map(_ => (Row?)row).Hold(row); } return S.Hold(0);", "")]
    [Arguments("Cell<Row?> previous = Cell.Constant<Row?>(null); for (int i = 0; i < 3; i++) { previous = Cell.Constant<Row?>(new Row(previous, l)); } return S.Hold(0);", "")]
    [Arguments("Cell<Row?> previous = Cell.Constant<Row?>(null); int i = 0; while (i++ < 3) { previous = Cell.Constant<Row?>(new Row(previous, l)); } return S.Hold(0);", "")]
    // The read after the loop gets the placeholder, from the states of the reads before the limit.
    [Arguments("Cell<Row?> previous = Cell.Constant<Row?>(null); foreach (int key in Keys) { Row row = new(previous, l.Map(t => t + key)); previous = Cell.Constant<Row?>(row); } return S.Hold(previous.Sample()!.Total.Sample());", "SF1001")]
    // The member of an object holds a cell of the object before. This shape overflowed the stack.
    [Arguments("Holder? h = null; for (int i = 0; i < 3; i++) { h = new Holder { C = l, Inner = Cell.Constant<Holder?>(h) }; } return S.Hold(0);", "")]
    [Arguments("object? h = l; for (int i = 0; i < 3; i++) { h = new ONode { C = Cell.Constant<object?>(h), Next = h }; } return S.Hold(0);", "")]
    // Each member of the object holds the object before.
    [Arguments("Tree2? t = null; for (int i = 0; i < 3; i++) { t = new Tree2 { A = t, B = t, C = l }; } return S.Hold(0);", "")]
    [Arguments("Tree3? t = null; for (int i = 0; i < 3; i++) { t = new Tree3 { A = t, B = t, D = t, C = l }; } return S.Hold(0);", "")]
    [Arguments("Tree4? t = null; for (int i = 0; i < 3; i++) { t = new Tree4 { A = t, B = t, D = t, E = t, C = l }; } return S.Hold(0);", "")]
    [Arguments("Tree6? t = null; for (int i = 0; i < 3; i++) { t = new Tree6 { A = t, B = t, D = t, E = t, F = t, G = t, C = l }; } return S.Hold(0);", "")]
    [Arguments("Tree8? t = null; for (int i = 0; i < 3; i++) { t = new Tree8 { A = t, B = t, D = t, E = t, F = t, G = t, H = t, I = t, C = l }; } return S.Hold(0);", "")]
    public async Task ALoopWhoseStatesGrowAtEachReadStopsAfterFewReads(string body, string rules)
    {
        CSharpCompilation compilation =
            AnalyzerHarness.Compile(
                source: GrowingSource.Replace(
                    oldValue: "BODY",
                    newValue: body,
                    comparisonType: StringComparison.Ordinal),
                libraries: [typeof(Cell<>).Assembly, typeof(CellExtensionMethods).Assembly, typeof(Maybe).Assembly],
                assemblyName: "Growing");

        using CancellationTokenSource stop = new();
        List<(int Size, int Height)> reads = [];

        IReadOnlyList<Diagnostic> diagnostics =
            AnalyzeOnASmallStack(
                compilation: compilation,
                readsALoopAgain: KeepsAndCancelsOverTheLimits(keep: reads.Add, stop: stop),
                cancellation: stop.Token);

        await Assert.That(reads.Count).IsLessThanOrEqualTo(MostReads);

        await Assert.That(diagnostics.Select(static diagnostic => diagnostic.Id))
            .IsEquivalentTo(rules.Split(separator: ',', options: StringSplitOptions.RemoveEmptyEntries));
    }

    // The most reads again of a loop, for all the loops of one block that keeps functions. The first
    // read gives the states, and a second read finds them the same. Without the sums of LoopState and
    // ObjectStore that count each function, query, and object one time, each read looks new. The walk
    // then reads the loop up to MaxReadsOfALoop times, or until it uses up the budget of bodies.
    private const int MostReadsOfAKeptFunction = 2;

    // The types that the blocks of ALoopThatKeepsFunctionsStopsAfterFewReads build.
    private const string KeptSource =
        """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using SodaFlow;

        public sealed class Cmd(int key, Action run, Cell<int> c)
        {
            public int Key { get; } = key;

            public Action Run { get; } = run;

            public Cell<int> C { get; } = c;
        }

        public sealed class RowButton(Cell<int> c)
        {
            public event Action? Clicked;

            public Cell<int> C { get; } = c;

            public void Click() => this.Clicked?.Invoke();
        }

        public sealed class Query(int k, Cell<int> c)
        {
            public IEnumerable<int> Items { get; } = new[] { 1, 2 }.Select(x => x + k);

            public Cell<int> C { get; } = c;
        }

        public sealed class Panel
        {
            private readonly List<Func<int>> reads = new();

            public Panel(Cell<int> c) => this.reads.Add(() => c.Sample());

            public int Count => this.reads.Count;
        }

        public sealed class Handler(Func<int, int> handle)
        {
            public Func<int, int> Handle { get; } = handle;
        }

        public static class Kept
        {
            private static readonly StreamSink<int> S = Stream.CreateSink<int>();

            private static readonly int[] Keys = [1, 2, 3];

            public static Cell<int> Build() => Cell.Loop<int>().WithoutCaptures(l => { BODY });

            private static IEnumerable<int> Plus(int k) => Keys.Select(x => x + k);
        }
        """;

    /// <summary>
    ///     A loop can keep a function, a query, or an object with a list of its
    ///     own. A block with such a loop gets its rules after few reads of the
    ///     loop. Each read makes the function, the query, or the list again.
    /// </summary>
    /// <remarks>
    ///     Before the shape of a state counted each of these one time, each read
    ///     looked new to the walk. The walk then read the loop until it used up
    ///     the budget of bodies of the block. Each call after that got SF1003.
    /// </remarks>
    /// <param name="body">The code of the block.</param>
    /// <param name="rules">The rules that the analyzer must report, with a comma between two.</param>
    [Test]
    [Arguments("List<Func<int>> list = []; foreach (int k in Keys) { list.Add(() => k); } return S.Hold(0);", "")]
    [Arguments("List<Cmd> list = []; foreach (int k in Keys) { list.Add(new Cmd(k, () => S.Send(k), l)); } return S.Hold(0);", "")]
    [Arguments("List<RowButton> rows = []; foreach (int k in Keys) { RowButton row = new(l); row.Clicked += () => S.Send(k); rows.Add(row); } return S.Hold(0);", "")]
    [Arguments("Dictionary<int, Action> actions = []; foreach (int k in Keys) { actions[k] = () => S.Send(k); } return S.Hold(0);", "")]
    [Arguments("List<Lazy<Cell<int>>> list = []; foreach (int k in Keys) { list.Add(new Lazy<Cell<int>>(() => l.Map(v => v + k))); } return S.Hold(0);", "")]
    // A query that a callee makes. The walk of each call makes a new query.
    [Arguments("List<IEnumerable<int>> queries = []; foreach (int k in Keys) { queries.Add(Plus(k)); } return S.Hold(0);", "")]
    [Arguments("IEnumerable<int> q = []; foreach (int k in Keys) { q = q.Concat(Plus(k)); } return S.Hold(0);", "")]
    [Arguments("List<Query> queries = []; foreach (int k in Keys) { queries.Add(new Query(k, l)); } return S.Hold(0);", "")]
    // An object whose constructor makes a list of its own, and puts a function in it.
    [Arguments("List<Panel> panels = []; foreach (int k in Keys) { panels.Add(new Panel(l.Map(v => v + k))); } return S.Hold(0);", "")]
    // Each handler calls the handler before it.
    [Arguments("Handler last = new(static x => x); foreach (int k in Keys) { Handler before = last; last = new Handler(x => before.Handle(x) + k); } return S.Hold(0);", "")]
    public async Task ALoopThatKeepsFunctionsStopsAfterFewReads(string body, string rules)
    {
        CSharpCompilation compilation =
            AnalyzerHarness.Compile(
                source: KeptSource.Replace(oldValue: "BODY", newValue: body, comparisonType: StringComparison.Ordinal),
                libraries: [typeof(Cell<>).Assembly, typeof(CellExtensionMethods).Assembly],
                assemblyName: "Kept");

        using CancellationTokenSource stop = new();
        List<(int Size, int Height)> reads = [];

        IReadOnlyList<Diagnostic> diagnostics =
            AnalyzeOnASmallStack(
                compilation: compilation,
                readsALoopAgain: KeepsAndCancelsOverTheLimits(keep: reads.Add, stop: stop),
                cancellation: stop.Token);

        await Assert.That(reads.Count).IsLessThanOrEqualTo(MostReadsOfAKeptFunction);

        await Assert.That(diagnostics.Select(static diagnostic => diagnostic.Id))
            .IsEquivalentTo(rules.Split(separator: ',', options: StringSplitOptions.RemoveEmptyEntries));
    }

    // The most bytes that the analysis of a block of ObjectsThatTakeEachOtherCostFewBytes allocates. Each of the two
    // blocks allocates less than a third of this. When two objects that take one object do not share its state, the
    // first block allocates 785 MB and the second one more than 13 GB.
    private const long MostBytesOfObjects = 150L * 1024 * 1024;

    /// <summary>
    ///     A block that makes objects, each from the looped cell and the objects
    ///     before it, costs in proportion to the objects. Code that composes
    ///     view models by hand has this form.
    /// </summary>
    /// <remarks>
    ///     A count of the bytes does not change with the load of the computer, as
    ///     a time does. The token only stops an analysis that does not end soon.
    /// </remarks>
    /// <param name="objects">The number of objects, each of a class of its own.</param>
    /// <param name="taken">The number of objects before it that each object takes.</param>
    [Test]
    [Arguments(13, 2)]
    [Arguments(16, 3)]
    public async Task ObjectsThatTakeEachOtherCostFewBytes(int objects, int taken)
    {
        CSharpCompilation compilation =
            AnalyzerHarness.Compile(
                source: Composed(objects: objects, taken: taken),
                libraries: [typeof(Cell<>).Assembly, typeof(CellExtensionMethods).Assembly],
                assemblyName: "Composed");

        using CancellationTokenSource stop = new(TimeSpan.FromMinutes(1));
        long bytes = 0;

        IReadOnlyList<Diagnostic> diagnostics =
            AnalyzeOnASmallStack(
                compilation: compilation,
                readsALoopAgain: null,
                cancellation: stop.Token,
                allocates: allocated => bytes = allocated);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(bytes).IsGreaterThan(0).And.IsLessThan(MostBytesOfObjects);
    }

    // The classes C0, C1, and so on, and a loop block that makes one object of each.
    private static string Composed(int objects, int taken)
    {
        string classes = string.Empty;
        string body = string.Empty;

        for (int index = 0; index < objects; index++)
        {
            int[] before = [.. Enumerable.Range(start: Math.Max(val1: 0, val2: index - taken), count: Math.Min(val1: index, val2: taken))];
            string parameters = string.Concat(before.Select(static one => $", C{one} d{one}"));
            string members = string.Concat(before.Select(static one => $" public C{one} D{one} {{ get; }} = d{one};"));

            classes += $"public sealed class C{index}(Cell<int> c{parameters}) {{ public Cell<int> V {{ get; }} = c.Map(x => x + 1);{members} }}\n";
            body += $"var o{index} = new C{index}(l{string.Concat(before.Select(static one => $", o{one}"))}); ";
        }

        return
            $$"""
              using SodaFlow;

              {{classes}}
              public static class Objects
              {
                  private static readonly StreamSink<int> S = Stream.CreateSink<int>();

                  public static Cell<int> Build() =>
                      Cell.Loop<int>().WithoutCaptures(l => { {{body}}return S.Snapshot(o{{objects - 1}}.V, (a, b) => a + b).Hold(0); });
              }
              """;
    }

    // An action for the walk that keeps the measure of each read again of a loop. It cancels the
    // token when a measure goes over a limit of LoopRegion, or after MostReads reads.
    private static Action<(int Size, int Height)> KeepsAndCancelsOverTheLimits(
        Action<(int Size, int Height)> keep,
        CancellationTokenSource stop)
    {
        int reads = 0;

        return left =>
        {
            keep(left);
            reads++;

            if (left.Size > LoopRegion.MaxSizeOfWhatALoopLeaves
                || left.Height > LoopRegion.MaxHeightOfWhatALoopLeaves
                || reads > MostReads)
            {
                stop.Cancel();
            }
        };
    }

    // Runs the analysis of each loop block on a thread with a small stack. A walk that goes too
    // deep thus stops the test process, also on a computer whose threads have large stacks.
    private static List<Diagnostic> AnalyzeOnASmallStack(
        CSharpCompilation compilation,
        Action<(int Size, int Height)>? readsALoopAgain,
        CancellationToken cancellation,
        Action<long>? allocates = null)
    {
        SodaFlowSymbols symbols = new(compilation);
        List<Diagnostic> found = [];
        ExceptionDispatchInfo? failure = null;

        Thread thread =
            new(
                start: () =>
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();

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
                                    cancellation: cancellation,
                                    readsALoopAgain: readsALoopAgain);
                            }
                        }
                    }
                    catch (Exception exception)
                    {
                        failure = ExceptionDispatchInfo.Capture(exception);
                    }

                    allocates?.Invoke(GC.GetAllocatedBytesForCurrentThread() - before);
                },
                maxStackSize: SmallStack);

        thread.Start();
        thread.Join();
        failure?.Throw();

        return found;
    }
}
