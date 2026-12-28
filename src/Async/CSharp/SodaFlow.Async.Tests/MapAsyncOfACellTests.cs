using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

/// <summary>
///     The MapAsync of a cell, which gives the state for the current input.
/// </summary>
public sealed class MapAsyncOfACellTests
{
    [Test]
    public async Task TheStateIsLoadingAndThenTheValueForEachInput()
    {
        CellSink<string> inputCellSink = Cell.CreateSink("a");
        Gates gates = new();

        using AsyncCell<int> found =
            inputCellSink.MapAsync(handleException: TestUtil.Unexpected, operation: gates.Run);

        List<string> states = [];
        using IListener listener = found.ValueCell.Listen(state => states.Add(Text(state)));
        await Assert.That(gates.Started).IsEquivalentTo(["a"]);

        gates.Release(input: "a", result: 1);
        TestUtil.WaitUntil(() => states.Count == 2);
        inputCellSink.Send("b");
        gates.Fail(input: "b", error: new InvalidOperationException("disk"));
        TestUtil.WaitUntil(() => states.Count == 4);
        inputCellSink.Send("c");
        gates.Release(input: "c", result: 3);
        TestUtil.WaitUntil(() => states.Count == 6);

        await Assert.That(states)
            .IsEquivalentTo(
                expected: ["loading", "loaded 1", "loading after 1", "failed disk", "loading after 1", "loaded 3"],
                ordering: CollectionOrdering.Matching);
    }

    // A lift of the input and the state finds no input with the answer to a different one.
    [Test]
    public async Task NoReaderFindsAnInputWithTheAnswerToADifferentInput()
    {
        CellSink<string> inputCellSink = Cell.CreateSink(string.Empty);
        Gates gates = new();

        using AsyncCell<int> found =
            inputCellSink.MapAsync(handleException: TestUtil.Unexpected, operation: gates.Run);

        ConcurrentQueue<string> pairs = [];

        using IListener listener =
            inputCellSink.Lift(cell2: found.ValueCell, f: static (input, state) => $"{input}: {Text(state)}")
                .Listen(pairs.Enqueue);

        gates.Release(input: string.Empty, result: 0);
        TestUtil.WaitUntil(() => pairs.Count == 2);
        inputCellSink.Send("paris");
        inputCellSink.Send("lyon");

        // The operation for "paris" gives its answer after a newer input replaced it.
        gates.Release(input: "paris", result: 5);
        gates.Release(input: "lyon", result: 4);
        TestUtil.WaitUntil(() => pairs.Count == 5);

        await Assert.That(pairs)
            .IsEquivalentTo(
                expected:
                [
                    ": loading", ": loaded 0", "paris: loading after 0", "lyon: loading after 0", "lyon: loaded 4"
                ],
                ordering: CollectionOrdering.Matching);
    }

    // A listener stops the answer to "a", and the pipeline reports that in a transaction of its own. A
    // second thread changes the input between the two. Each round gives that sequence or a different one,
    // and no sequence can show the report beside the new input.
    [Test]
    public async Task TheReportOfAnOldInputDoesNotBecomeTheStateOfTheNewOne()
    {
        for (int round = 0; round < 50; round++)
        {
            CellSink<string> inputCellSink = Cell.CreateSink("a");
            Gates gates = new();

            using AsyncCell<int> found =
                inputCellSink.MapAsync(handleException: TestUtil.Unexpected, operation: gates.Run);

            ConcurrentQueue<string> pairs = [];

            using IListener pairsListener =
                inputCellSink.Lift(cell2: found.ValueCell, f: static (input, state) => $"{input}: {Text(state)}")
                    .Listen(pairs.Enqueue);

            Thread? sending = null;

            using IListener throwing = found.ValueCell.Updates()
                .Listen(state =>
                {
                    if (sending != null || Text(state) != "loaded 1")
                    {
                        return;
                    }

                    sending = new Thread(() => inputCellSink.Send("b"));
                    sending.Start();
                    TestUtil.WaitUntil(() => (sending.ThreadState & ThreadState.WaitSleepJoin) != 0);

                    throw new InvalidOperationException("The test stops this answer.");
                });

            gates.Release(input: "a", result: 1);
            sending?.Join();
            gates.Release(input: "b", result: 2);
            TestUtil.WaitUntil(() => pairs.Contains("b: loaded 2"));

            await Assert.That(
                    pairs.Where(static pair =>
                        pair.StartsWith(value: "b: failed", comparisonType: StringComparison.Ordinal)))
                .IsEmpty();
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AnEqualInputStartsNothing(bool usesAComparer)
    {
        CellSink<string> inputCellSink = Cell.CreateSink("a");
        Gates gates = new();

        using AsyncCell<int> found =
            inputCellSink.MapAsync(
                handleException: TestUtil.Unexpected,
                operation: gates.Run,
                comparer: usesAComparer ? StringComparer.OrdinalIgnoreCase : null);

        inputCellSink.Send("a");
        inputCellSink.Send("A");
        inputCellSink.Send("b");

        string[] expected = usesAComparer ? ["a", "b"] : ["a", "A", "b"];
        await Assert.That(gates.Started).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);

        await Assert.That(gates.IsCanceled("a")).IsTrue();
    }

    [Test]
    public async Task TheFirstOperationStartsAfterTheTransactionThatMakesTheCell()
    {
        Cell<string> inputCell = Cell.Constant("a");
        Gates gates = new();
        int startedInside = -1;

        using AsyncCell<int> found = Transaction.Run(() =>
        {
            AsyncCell<int> made = inputCell.MapAsync(handleException: TestUtil.Unexpected, operation: gates.Run);
            startedInside = gates.Started.Count;

            return made;
        });

        await Assert.That(startedInside).IsEqualTo(0);
        await Assert.That(gates.Started.Count).IsEqualTo(1);
    }

    [Test]
    public async Task AnInputInATransactionThatFailsStartsNothingAndChangesNoState()
    {
        CellSink<string> inputCellSink = Cell.CreateSink("a");
        Gates gates = new();

        using AsyncCell<int> found =
            inputCellSink.MapAsync(handleException: TestUtil.Unexpected, operation: gates.Run);

        gates.Release(input: "a", result: 1);
        TestUtil.WaitUntil(() => Text(found.ValueCell.Sample()) == "loaded 1");

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    inputCellSink.Send("b");

                    throw new InvalidOperationException("The test fails this transaction.");
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(Text(found.ValueCell.Sample())).IsEqualTo("loaded 1");
        await Assert.That(gates.Started).IsEquivalentTo(["a"]);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ADisposalCancelsAndKeepsTheState(bool whileLoading)
    {
        CellSink<string> inputCellSink = Cell.CreateSink("a");
        Gates gates = new();

        AsyncCell<int> found =
            inputCellSink.MapAsync(handleException: TestUtil.Unexpected, operation: gates.Run);

        if (!whileLoading)
        {
            gates.Release(input: "a", result: 1);
            TestUtil.WaitUntil(() => Text(found.ValueCell.Sample()) == "loaded 1");
        }

        found.Dispose();
        inputCellSink.Send("b");
        found.Dispose();

        await Assert.That(gates.IsCanceled("a")).IsEqualTo(whileLoading);
        await Assert.That(gates.Started).IsEquivalentTo(["a"]);
        await Assert.That(Text(found.ValueCell.Sample())).IsEqualTo(whileLoading ? "loading" : "loaded 1");
    }

    // The next input comes from the state. The state changes in the transaction of the input, thus the
    // loop needs a defer.
    [Test]
    public async Task TheInputCanComeFromTheStateThroughALoop()
    {
        AsyncCell<int>? made = null;

        Cell<int> inputCell = Cell.Loop<int>()
            .WithoutCaptures(inputCellLoop =>
            {
                made = inputCellLoop.MapAsync(
                    handleException: TestUtil.Unexpected,
                    operation: static async (n, token) =>
                    {
                        await Task.Delay(millisecondsDelay: 1, cancellationToken: token).ConfigureAwait(false);

                        return n + 1;
                    });

                return Operational.Defer(
                        made.ValueCell.Updates()
                            .Choose(static state =>
                                state.Match(
                                    onLoading: static _ => Maybe<int>.None,
                                    onLoaded: static n => Maybe.SomeIf(condition: n < 3, value: n),
                                    onFailed: static _ => Maybe<int>.None)))
                    .Hold(0);
            });

        TestUtil.WaitUntil(() => made?.ValueCell.Sample().Equals(AsyncValue<int>.Loaded(3)) == true);
        await Assert.That(inputCell.Sample()).IsEqualTo(2);
        made?.Dispose();
    }

    [Test]
    public async Task AListenerOfTheStateKeepsThePipeline()
    {
        CellSink<string> inputCellSink = Cell.CreateSink("a");
        ConcurrentQueue<string> states = [];
        IListener listener = ListenToANewCell(inputCellSink: inputCellSink, log: states.Enqueue);

        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        inputCellSink.Send("bcd");
        TestUtil.WaitUntil(() => states.Contains("loaded 3"));
        listener.Dispose();
        await Assert.That(states.Last()).IsEqualTo("loaded 3");
    }

    [Test]
    public async Task TwoStatesAreEqualWhenTheyAreTheSameCaseWithEqualValues()
    {
        InvalidOperationException error = new("disk");

        AsyncValue<string>[] states =
        [
            AsyncValue<string>.Loading(Maybe.None),
            AsyncValue<string>.Loading(Maybe.Some("a")),
            AsyncValue<string>.Loaded("a"),
            AsyncValue<string>.Loaded("b"),
            AsyncValue<string>.Failed(error),
            AsyncValue<string>.Failed(new InvalidOperationException("disk"))
        ];

        AsyncValue<string>[] same =
        [
            AsyncValue<string>.Loading(Maybe.None),
            AsyncValue<string>.Loading(Maybe.Some("a")),
            AsyncValue<string>.Loaded("a"),
            AsyncValue<string>.Loaded("b"),
            AsyncValue<string>.Failed(error)
        ];

        for (int i = 0; i < states.Length; i++)
        {
            for (int j = 0; j < same.Length; j++)
            {
                await Assert.That(states[i].Equals(same[j])).IsEqualTo(i == j);
                await Assert.That(states[i].Equals((object)same[j])).IsEqualTo(i == j);
                await Assert.That(states[i] == same[j]).IsEqualTo(i == j);
                await Assert.That(states[i] != same[j]).IsEqualTo(i != j);
            }
        }

        await Assert.That(states[2].GetHashCode()).IsEqualTo(same[2].GetHashCode());
        await Assert.That(states[0].Equals(null)).IsFalse();

        AsyncValue<string>? none = null;
        await Assert.That(states[0] == none).IsFalse();
        await Assert.That(none == states[0]).IsFalse();
        await Assert.That(none == null).IsTrue();

        await Assert.That(states.Take(5).Select(static state => state.ToString()))
            .IsEquivalentTo(
                expected: ["Loading", "Loading (last a)", "Loaded (a)", "Loaded (b)", "Failed (disk)"],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task MatchVoidRunsTheActionOfTheCase()
    {
        List<string> log = [];

        foreach (AsyncValue<int> state in (AsyncValue<int>[])
                 [
                     AsyncValue<int>.Loading(Maybe.Some(1)), AsyncValue<int>.Loaded(2),
                     AsyncValue<int>.Failed(new InvalidOperationException("disk"))
                 ])
        {
            state.MatchVoid(
                onLoading: last => log.Add($"loading {last.ValueOr(0)}"),
                onLoaded: value => log.Add($"loaded {value}"),
                onFailed: error => log.Add(error.Message));
        }

        await Assert.That(log)
            .IsEquivalentTo(expected: ["loading 1", "loaded 2", "disk"], ordering: CollectionOrdering.Matching);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IListener ListenToANewCell(Cell<string> inputCellSink, Action<string> log) =>
        inputCellSink.MapAsync(
                handleException: TestUtil.Unexpected,
                operation: static (input, _) => Task.FromResult(input.Length))
            .ValueCell.Listen(state => log(Text(state)));

    private static string Text(AsyncValue<int> state) =>
        state.Match(
            onLoading: static last =>
                last.Match(onSome: static value => $"loading after {value}", onNone: static () => "loading"),
            onLoaded: static value => $"loaded {value}",
            onFailed: static error => $"failed {error.Message}");

    // The gate of an input does not obey its token. Thus, an operation can give its answer after a newer
    // input replaced it.
    private sealed class Gates
    {
        private readonly ConcurrentDictionary<string, bool> canceled = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<int>> gates = new();

        public ConcurrentQueue<string> Started { get; } = [];

        public bool IsCanceled(string input) => this.canceled.ContainsKey(input);

        public void Release(string input, int result) => this.GateFor(input).TrySetResult(result);

        public void Fail(string input, Exception error) => this.GateFor(input).TrySetException(error);

        public Task<int> Run(string input, CancellationToken token)
        {
            this.Started.Enqueue(input);
            token.Register(() => this.canceled[input] = true);

            return this.GateFor(input).Task;
        }

        private TaskCompletionSource<int> GateFor(string input) =>
            this.gates.GetOrAdd(key: input, valueFactory: static _ => new TaskCompletionSource<int>());
    }
}
