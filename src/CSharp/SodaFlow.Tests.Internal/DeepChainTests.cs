using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Tests long chains of demand nodes on a thread with a small stack. A walk
///     that uses one stack frame for each node stops the process with a stack
///     overflow, and no code can catch that. Thus, a test that fails here stops
///     the test run.
/// </summary>
/// <remarks>
///     Each chain is a left fold, as <c>total = total.Lift(amount, f)</c> makes
///     one. The thread has 256 KB of stack. On that thread, a chain of 500 nodes
///     stopped the process before the change that these tests are for.
/// </remarks>
public sealed class DeepChainTests
{
    private const int Length = 20_000;

    private const int StackSize = 256 * 1024;

    // The first firing of a chain that nothing observes unlinks each node of it, in the last phase.
    [Test]
    public async Task AFiringUnlinksALongChainOfMappedStreams()
    {
        (StreamSink<long> sink, DemandStreamNode<long> last) =
            RunOnASmallStack(static () =>
            {
                StreamSink<long> s = Stream.CreateSink<long>();
                Stream<long> chain = s;

                for (int i = 0; i < Length; i++)
                {
                    chain = chain.Map(static v => v + 1);
                }

                s.Send(1);

                return (s, (DemandStreamNode<long>)chain.Node);
            });

        await Assert.That(last.IsUnlinked).IsTrue();
        await Assert.That(sink.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    // A listener on a chain that unlinked links each node of it again.
    [Test]
    public async Task AListenLinksALongChainOfMappedStreamsAgain()
    {
        List<long> received =
            RunOnASmallStack(static () =>
            {
                StreamSink<long> s = Stream.CreateSink<long>();
                Stream<long> chain = s;

                for (int i = 0; i < Length; i++)
                {
                    chain = chain.Map(static v => v + 1);
                }

                s.Send(1);

                List<long> values = [];

                using (chain.Listen(values.Add))
                {
                    s.Send(2);
                }

                return values;
            });

        await Assert.That(received).IsEquivalentTo([2L + Length]);
    }

    // A sample of a chain that unlinked reads each node of it.
    [Test]
    public async Task ASampleReadsALongChainOfMappedCells()
    {
        long sampled =
            RunOnASmallStack(static () =>
            {
                CellSink<long> s = Cell.CreateSink(0L);
                Cell<long> chain = s;

                for (int i = 0; i < Length; i++)
                {
                    chain = chain.Map(static v => v + 1);
                }

                s.Send(1);

                return chain.Sample();
            });

        await Assert.That(sampled).IsEqualTo(1L + Length);
    }

    // A listener on the updates of a chain of cells that unlinked links each node of it again.
    [Test]
    public async Task AListenLinksALongChainOfLiftedCellsAgain()
    {
        List<long> received =
            RunOnASmallStack(static () =>
            {
                CellSink<long> s = Cell.CreateSink(0L);
                CellSink<long> step = Cell.CreateSink(1L);
                Cell<long> chain = s;

                for (int i = 0; i < Length; i++)
                {
                    chain = chain.Lift(cell2: step, f: static (t, a) => t + a);
                }

                s.Send(1);

                List<long> values = [];

                using (chain.Updates().Listen(values.Add))
                {
                    s.Send(2);
                }

                return values;
            });

        await Assert.That(received).IsEquivalentTo([2L + Length]);
    }

    // A lazy sample of a chain that unlinked reads the pending update of each node of it, and with no
    // update the committed value.
    [Test]
    public async Task ALazySampleReadsALongChainOfMappedCells()
    {
        long sampled =
            RunOnASmallStack(static () =>
            {
                CellSink<long> s = Cell.CreateSink(0L);
                Cell<long> chain = MappedChain(s);

                s.Send(1);

                return Cell.ConstantLazy(chain.SampleLazy()).Sample();
            });

        await Assert.That(sampled).IsEqualTo(1L + Length);
    }

    // A lazy sample reads the committed value, as Sample does. Thus, a send in its transaction does
    // not change the value. The read goes through each node of a chain that unlinked.
    [Test]
    public async Task ALazySampleReadsTheCommittedValueOfALongChainOfMappedCells()
    {
        long sampled =
            RunOnASmallStack(static () =>
            {
                CellSink<long> s = Cell.CreateSink(0L);
                Cell<long> chain = MappedChain(s);

                s.Send(1);

                Cell<long> held = Transaction.Run(() =>
                {
                    s.Send(5);

                    return Cell.ConstantLazy(chain.SampleLazy());
                });

                return held.Sample();
            });

        await Assert.That(sampled).IsEqualTo(1L + Length);
    }

    // As above, through lifts. A lift reads the committed value of each input.
    [Test]
    public async Task ALazySampleReadsTheCommittedValueOfALongChainOfLiftedCells()
    {
        long sampled =
            RunOnASmallStack(static () =>
            {
                CellSink<long> s = Cell.CreateSink(0L);
                CellSink<long> step = Cell.CreateSink(1L);
                Cell<long> chain = s;

                for (int i = 0; i < Length; i++)
                {
                    chain = chain.Lift(cell2: step, f: static (t, a) => t + a);
                }

                s.Send(1);

                Cell<long> held = Transaction.Run(() =>
                {
                    s.Send(5);
                    step.Send(2);

                    return Cell.ConstantLazy(chain.SampleLazy());
                });

                return held.Sample();
            });

        await Assert.That(sampled).IsEqualTo(1L + Length);
    }

    // A read in the last phase gives the value at the end of the transaction. Through a chain that
    // unlinked, it pulls the pending update of each node. A bindable built in the transaction of a
    // send reads its first value so.
    [Test]
    public async Task AReadAtTheCloseGivesTheUpdateOfALongChainOfMappedCells()
    {
        long read =
            RunOnASmallStack(static () =>
            {
                CellSink<long> s = Cell.CreateSink(0L);
                Cell<long> chain = MappedChain(s);

                s.Send(1);

                return CloseReads.ReadAtTheClose(cell: chain, send: () => s.Send(5));
            });

        await Assert.That(read).IsEqualTo(5L + Length);
    }

    // As above, through lifts. A lift pulls the pending update of each input.
    [Test]
    public async Task AReadAtTheCloseGivesTheUpdateOfALongChainOfLiftedCells()
    {
        long read =
            RunOnASmallStack(static () =>
            {
                CellSink<long> s = Cell.CreateSink(0L);
                CellSink<long> step = Cell.CreateSink(1L);
                Cell<long> chain = s;

                for (int i = 0; i < Length; i++)
                {
                    chain = chain.Lift(cell2: step, f: static (t, a) => t + a);
                }

                s.Send(1);

                return CloseReads.ReadAtTheClose(
                    cell: chain,
                    send: () =>
                    {
                        s.Send(5);
                        step.Send(2);
                    });
            });

        await Assert.That(read).IsEqualTo(5L + 2L * Length);
    }

    // A sample in the transaction that builds a chain forces the first value of each node of it. The
    // sample phase of the transaction did not force them before the sample.
    [Test]
    public async Task ASampleInTheTransactionThatBuildsALongChainOfMappedCellsForcesEachNode()
    {
        long sampled =
            RunOnASmallStack(static () =>
                Transaction.Run(static () => MappedChain(Cell.CreateSink(1L)).Sample()));

        await Assert.That(sampled).IsEqualTo(1L + Length);
    }

    // As above, through lifts. A lift reads the committed value of each input for its first value.
    [Test]
    public async Task ASampleInTheTransactionThatBuildsALongChainOfLiftedCellsForcesEachNode()
    {
        long sampled =
            RunOnASmallStack(static () =>
                Transaction.Run(static () =>
                {
                    CellSink<long> step = Cell.CreateSink(1L);
                    Cell<long> chain = Cell.CreateSink(1L);

                    for (int i = 0; i < Length; i++)
                    {
                        chain = chain.Lift(cell2: step, f: static (t, a) => t + a);
                    }

                    return chain.Sample();
                }));

        await Assert.That(sampled).IsEqualTo(1L + Length);
    }

    // A listener on a chain of switches that unlinked links each switch again. Each switch selects the
    // switch before it, thus the selection is the input that links first.
    [Test]
    public async Task AListenLinksALongChainOfSwitchesAgain()
    {
        List<long> received =
            RunOnASmallStack(static () =>
            {
                CellSink<long> s = Cell.CreateSink(0L);
                Cell<long> chain = SwitchedChain(s);

                s.Send(1);

                List<long> values = [];

                using (chain.Updates().Listen(values.Add))
                {
                    s.Send(2);
                }

                return values;
            });

        await Assert.That(received).IsEquivalentTo([2L]);
    }

    // A sample of a chain of switches that unlinked reads each selection.
    [Test]
    public async Task ASampleReadsALongChainOfSwitches()
    {
        long sampled =
            RunOnASmallStack(static () =>
            {
                CellSink<long> s = Cell.CreateSink(0L);
                Cell<long> chain = SwitchedChain(s);

                s.Send(1);

                return chain.Sample();
            });

        await Assert.That(sampled).IsEqualTo(1L);
    }

    // A lazy sample of a chain of switches that unlinked reads the committed selection of each
    // switch.
    [Test]
    public async Task ALazySampleReadsTheCommittedValueOfALongChainOfSwitches()
    {
        long sampled =
            RunOnASmallStack(static () =>
            {
                CellSink<long> s = Cell.CreateSink(0L);
                Cell<long> chain = SwitchedChain(s);

                s.Send(1);

                Cell<long> held = Transaction.Run(() =>
                {
                    s.Send(5);

                    return Cell.ConstantLazy(chain.SampleLazy());
                });

                return held.Sample();
            });

        await Assert.That(sampled).IsEqualTo(1L);
    }

    // A read in the last phase gives the selection at the end of the transaction of each switch of a
    // chain that unlinked.
    [Test]
    public async Task AReadAtTheCloseGivesTheUpdateOfALongChainOfSwitches()
    {
        long read =
            RunOnASmallStack(static () =>
            {
                CellSink<long> s = Cell.CreateSink(0L);
                Cell<long> chain = SwitchedChain(s);

                s.Send(1);

                return CloseReads.ReadAtTheClose(cell: chain, send: () => s.Send(5));
            });

        await Assert.That(read).IsEqualTo(5L);
    }

    // The link again goes from the top of a chain down. A function that throws stops it at its node.
    // Each node above that node is linked, with no listener below it, and the next firing unlinks it,
    // as after an unlisten.
    [Test]
    public async Task TheNextFiringUnlinksTheNodesAboveAFunctionThatThrowsInALinkAgain()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(0);
        StrongBox<bool> fails = new(false);
        List<Cell<int>> chain = [];
        Cell<int> last = sourceCellSink;

        for (int i = 0; i < 6; i++)
        {
            bool throws = i == 3;

            last = last.Map(v => throws && fails.Value ? throw new InvalidOperationException("map") : v + 1);
            chain.Add(last);
        }

        sourceCellSink.Send(1);

        bool[] unlinkedAfterTheFirstFiring = [.. chain.Select(IsUnlinked)];
        int linksOfTheSourceAfterTheFirstFiring = sourceCellSink.Updates().Node.GetListenersCopy().Count;

        // A change while the chain is unlinked, thus the link again runs each function.
        fails.Value = true;
        sourceCellSink.Send(2);

        await Assert.That(() => last.Updates().Listen(static _ => { })).ThrowsExactly<InvalidOperationException>();

        bool[] unlinkedAfterTheThrow = [.. chain.Select(IsUnlinked)];

        fails.Value = false;
        sourceCellSink.Send(3);

        await Assert.That(unlinkedAfterTheFirstFiring).IsEquivalentTo([true, true, true, true, true, true]);
        await Assert.That(unlinkedAfterTheThrow).IsEquivalentTo([false, false, false, true, true, true]);
        await Assert.That(chain.Select(IsUnlinked)).IsEquivalentTo([true, true, true, true, true, true]);

        await Assert.That(sourceCellSink.Updates().Node.GetListenersCopy().Count)
            .IsEqualTo(linksOfTheSourceAfterTheFirstFiring);

        return;

        static bool IsUnlinked(Cell<int> cell) => ((DemandStreamNode<int>)cell.Updates().Node).IsUnlinked;
    }

    // A chain of maps that each add one, on the cell.
    private static Cell<long> MappedChain(Cell<long> cell)
    {
        Cell<long> chain = cell;

        for (int i = 0; i < Length; i++)
        {
            chain = chain.Map(static v => v + 1);
        }

        return chain;
    }

    // A chain of switches, each of a constant that holds the cell before it.
    private static Cell<long> SwitchedChain(Cell<long> cell)
    {
        Cell<long> chain = cell;

        for (int i = 0; i < Length; i++)
        {
            chain = Cell.Constant(chain).SwitchC();
        }

        return chain;
    }

    // Runs the code on a new thread with a small stack, and gives its result or its throw.
    private static T RunOnASmallStack<T>(Func<T> code)
    {
        // An array of one element holds the result, thus no default value of T is necessary.
        T[] result = new T[1];
        ExceptionDispatchInfo? failure = null;

        Thread thread =
            new(
                start: () =>
                {
                    try
                    {
                        result[0] = code();
                    }
                    catch (Exception e)
                    {
                        failure = ExceptionDispatchInfo.Capture(e);
                    }
                },
                maxStackSize: StackSize);

        thread.Start();
        thread.Join();
        failure?.Throw();

        return result[0];
    }
}
