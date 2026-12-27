using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class StreamTests
{
    [Test]
    public async Task AsStreamOnAPlainStreamIsThatStream()
    {
        Stream<int> stream = Stream.Never<int>();

        await Assert.That(stream.AsStream()).IsSameReferenceAs(stream);
    }

    [Test]
    public async Task TestStreamSend()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];
        IListener listener = streamSink.Listen(@out.Add);
        streamSink.Send(5);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
        streamSink.Send(6);
        await Assert.That(@out).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
    }

    // A stream sink with no function that combines the values takes one send in each transaction. The
    // message names the factories that make a sink that takes more. A cell sink and a behavior sink
    // keep the last value, thus they do not throw.
    [Test]
    public async Task ASecondSendInATransactionNamesTheFactoriesThatCombineTheValues()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> cellSink = Cell.CreateSink(0);
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(0);

        InvalidOperationException? actual = null;

        try
        {
            Transaction.RunVoid(() =>
            {
                streamSink.Send(1);
                streamSink.Send(2);
            });
        }
        catch (InvalidOperationException e)
        {
            actual = e;
        }

        Transaction.RunVoid(() =>
        {
            cellSink.Send(1);
            cellSink.Send(2);
            behaviorSink.Send(1);
            behaviorSink.Send(2);
        });

        await Assert.That(actual?.Message)
            .IsEqualTo(
                "A stream sink takes one send in each transaction. To send to it more than once in a transaction, make it with a function that combines the values: Stream.CreateSink(coalesce) in C#, or StreamSink.createWithCoalesce or sinkWithCoalesceS in F#.");

        await Assert.That(cellSink.Sample()).IsEqualTo(2);
        await Assert.That(behaviorSink.Sample()).IsEqualTo(2);
    }

    [Test]
    public async Task TestStreamSendInCallbackThrowsException()
    {
        InvalidOperationException? actual = null;

        StreamSink<int> streamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();

        using (streamSink.Listen(secondStreamSink.Send))
        {
            try
            {
                streamSink.Send(5);
            }
            catch (InvalidOperationException e)
            {
                actual = e;
            }
        }

        await Assert.That(actual).IsNotNull();
        await Assert.That(actual?.Message).IsEqualTo("Send may not be called inside a callback, such as a listener or the function of Map. To send from there, call Transaction.Post (Transaction.post in F#), which sends after this transaction, or compute the value in the graph.");
    }

    [Test]
    public async Task TestStreamSendInMapThrowsException()
    {
        InvalidOperationException? actual = null;

        StreamSink<int> streamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();

        using (streamSink.Map(v =>
                   {
                       secondStreamSink.Send(v);
                       return Unit.Value;
                   })
                   .Listen(static _ =>
                   {
                   }))
        {
            try
            {
                streamSink.Send(5);
            }
            catch (InvalidOperationException e)
            {
                actual = e;
            }
        }

        await Assert.That(actual).IsNotNull();
        await Assert.That(actual?.Message).IsEqualTo("Send may not be called inside a callback, such as a listener or the function of Map. To send from there, call Transaction.Post (Transaction.post in F#), which sends after this transaction, or compute the value in the graph.");
    }

    [Test]
    public async Task TestStreamSendInCellMapThrowsException()
    {
        InvalidOperationException? actual = null;

        CellSink<int> cellSink = Cell.CreateSink(5);
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();

        try
        {
            using (cellSink.Map(v =>
                       {
                           secondStreamSink.Send(v);
                           return Unit.Value;
                       })
                       .Listen(static _ =>
                       {
                       }))
            {
            }
        }
        catch (InvalidOperationException e)
        {
            actual = e;
        }

        await Assert.That(actual).IsNotNull();
        await Assert.That(actual?.Message).IsEqualTo("Send may not be called inside a callback, such as a listener or the function of Map. To send from there, call Transaction.Post (Transaction.post in F#), which sends after this transaction, or compute the value in the graph.");
    }

    [Test]
    public async Task TestStreamSendInCellLiftThrowsException()
    {
        InvalidOperationException? actual = null;

        Cell<int> cell = Cell.Constant(5);
        Cell<int> secondCell = Cell.Constant(7);
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();

        try
        {
            using (cell.Lift(
                           cell2: secondCell,
                           f: (_, _) =>
                           {
                               secondStreamSink.Send(5);
                               return Unit.Value;
                           })
                       .Listen(static _ =>
                       {
                       }))
            {
            }
        }
        catch (InvalidOperationException e)
        {
            actual = e;
        }

        await Assert.That(actual).IsNotNull();
        await Assert.That(actual?.Message).IsEqualTo("Send may not be called inside a callback, such as a listener or the function of Map. To send from there, call Transaction.Post (Transaction.post in F#), which sends after this transaction, or compute the value in the graph.");
    }

    [Test]
    public async Task TestStreamSendInCellApplyThrowsException()
    {
        InvalidOperationException? actual = null;

        Cell<int> cell = Cell.Constant(5);
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();

        Cell<Func<int, Unit>> secondCell =
            Cell.Constant<Func<int, Unit>>(_ =>
            {
                secondStreamSink.Send(5);
                return Unit.Value;
            });

        try
        {
            using (cell.Apply(secondCell)
                       .Listen(static _ =>
                       {
                       }))
            {
            }
        }
        catch (InvalidOperationException e)
        {
            actual = e;
        }

        await Assert.That(actual).IsNotNull();
        await Assert.That(actual?.Message).IsEqualTo("Send may not be called inside a callback, such as a listener or the function of Map. To send from there, call Transaction.Post (Transaction.post in F#), which sends after this transaction, or compute the value in the graph.");
    }

    [Test]
    public async Task TestMap()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Stream<string> stream = streamSink.Map(static x => (x + 2).ToString());
        List<string> @out = [];
        IListener listener = stream.Listen(@out.Add);
        streamSink.Send(5);
        streamSink.Send(3);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ["7", "5"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestOrElseNonSimultaneous()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        List<int> @out = [];
        IListener listener = firstStreamSink.OrElse(secondStreamSink).Listen(@out.Add);
        firstStreamSink.Send(7);
        secondStreamSink.Send(9);
        firstStreamSink.Send(8);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [7, 9, 8], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestOrElseSimultaneous1()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>(static (_, r) => r);
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>(static (_, r) => r);
        List<int> @out = [];
        IListener listener = secondStreamSink.OrElse(firstStreamSink).Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(7);
            secondStreamSink.Send(60);
        });

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(9);
        });

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(7);
            firstStreamSink.Send(60);
            secondStreamSink.Send(8);
            secondStreamSink.Send(90);
        });

        Transaction.RunVoid(() =>
        {
            secondStreamSink.Send(8);
            secondStreamSink.Send(90);
            firstStreamSink.Send(7);
            firstStreamSink.Send(60);
        });

        Transaction.RunVoid(() =>
        {
            secondStreamSink.Send(8);
            firstStreamSink.Send(7);
            secondStreamSink.Send(90);
            firstStreamSink.Send(60);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [60, 9, 90, 90, 90], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestOrElseSimultaneous2()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Stream<int> secondStream = streamSink.Map(static x => 2 * x);
        List<int> @out = [];
        IListener listener = streamSink.OrElse(secondStream).Listen(@out.Add);
        streamSink.Send(7);
        streamSink.Send(9);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [7, 9], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestOrElseLeftBias()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Stream<int> secondStream = streamSink.Map(static x => 2 * x);
        List<int> @out = [];
        IListener listener = secondStream.OrElse(streamSink).Listen(@out.Add);
        streamSink.Send(7);
        streamSink.Send(9);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [14, 18], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestMergeNonSimultaneous()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        IListener listener =
            firstStreamSink.Merge(stream2: secondStreamSink, f: static (x, y) => x + y).Listen(@out.Add);

        firstStreamSink.Send(7);
        secondStreamSink.Send(9);
        firstStreamSink.Send(8);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [7, 9, 8], ordering: CollectionOrdering.Matching);
    }

    // A merge of a list folds the simultaneous values from the first stream in the list, whatever
    // the sequence of the sends. A function that is not associative shows the sequence.
    [Test]
    public async Task TestMergeListFoldsInListOrder()
    {
        StreamSink<string> firstStreamSink = Stream.CreateSink<string>();
        StreamSink<string> secondStreamSink = Stream.CreateSink<string>();
        StreamSink<string> thirdStreamSink = Stream.CreateSink<string>();
        List<string> @out = [];

        IListener listener =
            new[] { firstStreamSink.AsStream(), secondStreamSink.AsStream(), thirdStreamSink.AsStream() }
                .Merge(static (left, right) => left + "," + right)
                .Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            thirdStreamSink.Send("c");
            firstStreamSink.Send("a");
            secondStreamSink.Send("b");
        });

        Transaction.RunVoid(() =>
        {
            thirdStreamSink.Send("c");
            firstStreamSink.Send("a");
        });

        secondStreamSink.Send("b");
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: ["a,b,c", "a,c", "b"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestMergeSimultaneous()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Stream<int> secondStream = streamSink.Map(static x => 2 * x);
        List<int> @out = [];
        IListener listener = streamSink.Merge(stream2: secondStream, f: static (x, y) => x + y).Listen(@out.Add);
        streamSink.Send(7);
        streamSink.Send(9);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [21, 27], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCoalesce()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>(static (x, y) => x + y);
        List<int> @out = [];
        IListener listener = streamSink.Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            streamSink.Send(2);
        });

        Transaction.RunVoid(() =>
        {
            streamSink.Send(8);
            streamSink.Send(40);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [2, 48], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCoalesce2()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>(static (x, y) => x + y);
        List<int> @out = [];
        IListener listener = streamSink.Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            streamSink.Send(1);
            streamSink.Send(2);
            streamSink.Send(3);
            streamSink.Send(4);
            streamSink.Send(5);
        });

        Transaction.RunVoid(() =>
        {
            streamSink.Send(6);
            streamSink.Send(7);
            streamSink.Send(8);
            streamSink.Send(9);
            streamSink.Send(10);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [15, 40], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestFilter()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        List<char> @out = [];
        IListener listener = streamSink.Filter(char.IsUpper).Listen(@out.Add);
        streamSink.Send('H');
        streamSink.Send('o');
        streamSink.Send('I');
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ['H', 'I'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestFilterSome()
    {
        StreamSink<Maybe<string>> streamSink = Stream.CreateSink<Maybe<string>>();
        List<string> @out = [];
        IListener listener = streamSink.FilterSome().Listen(@out.Add);
        streamSink.Send(Maybe.Some("tomato"));
        streamSink.Send(Maybe.None);
        streamSink.Send(Maybe.Some("peach"));
        streamSink.Send(Maybe.None);
        streamSink.Send(Maybe.Some("pear"));
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: ["tomato", "peach", "pear"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestChoose()
    {
        StreamSink<string> streamSink = Stream.CreateSink<string>();
        List<int> @out = [];

        IListener listener =
            streamSink.Choose(static v => int.TryParse(s: v, result: out int n) ? Maybe.Some(n) : Maybe.None)
                .Listen(@out.Add);

        streamSink.Send("1");
        streamSink.Send("tomato");
        streamSink.Send("2");
        streamSink.Send(string.Empty);
        streamSink.Send("3");
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestChooseMatchesMapThenFilterSome()
    {
        StreamSink<string> streamSink = Stream.CreateSink<string>();
        List<int> chosen = [];
        List<int> mapped = [];

        Func<string, Maybe<int>> f = static v => int.TryParse(s: v, result: out int n) ? Maybe.Some(n) : Maybe.None;

        IListener firstListener = streamSink.Choose(f).Listen(chosen.Add);
        IListener secondListener = streamSink.Map(f).FilterSome().Listen(mapped.Add);

        streamSink.Send("1");
        streamSink.Send("tomato");
        streamSink.Send("2");

        firstListener.Dispose();
        secondListener.Dispose();

        await Assert.That(chosen).IsEquivalentTo(expected: mapped, ordering: CollectionOrdering.Matching);
        await Assert.That(chosen).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestChooseNoneFiresNothing()
    {
        StreamSink<string> streamSink = Stream.CreateSink<string>();
        List<int> @out = [];
        IListener listener = streamSink.Choose(static _ => Maybe<int>.None).Listen(@out.Add);
        streamSink.Send("1");
        streamSink.Send("2");
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: Array.Empty<int>(), ordering: CollectionOrdering.Matching);
    }

#if NET
    // See TheOverloadsWithAStateAllocateNothing in MaybeTests for the guard.
    //
    // Each pair is two graphs of one node that fire the same values to one listener. A send costs
    // the same bytes for its transaction in each graph. Thus, the two costs are equal unless one
    // node allocates at each firing. A FilterSome or a Choose that matched through a delegate got
    // a closure and a delegate at each firing. That was 96 bytes more than the other graph.
    [Test]
    public async Task FilterSomeAndChooseAllocateWhatAFilterAndAMapAllocate()
    {
        await Assert.That(BytesForEachSend(build: static stream => stream.FilterSome(), value: Maybe.Some(1)))
            .IsEqualTo(
                BytesForEachSend(
                    build: static stream => stream.Filter(static m => m.HasValue()),
                    value: Maybe.Some(1)));

        await Assert.That(BytesForEachSend(build: static stream => stream.FilterSome(), value: Maybe<int>.None))
            .IsEqualTo(
                BytesForEachSend(
                    build: static stream => stream.Filter(static m => m.HasValue()),
                    value: Maybe<int>.None));

        await Assert.That(BytesForEachSend(build: static stream => stream.Choose(Maybe.Some), value: 1))
            .IsEqualTo(BytesForEachSend(build: static stream => stream.Map(static v => v), value: 1));

        await Assert.That(
                BytesForEachSend(build: static stream => stream.Choose(static _ => Maybe<int>.None), value: 1))
            .IsEqualTo(BytesForEachSend(build: static stream => stream.Filter(static _ => false), value: 1));
    }

    private static long BytesForEachSend<TIn, TOut>(Func<Stream<TIn>, Stream<TOut>> build, TIn value)
    {
        const int sends = 1000;
        StreamSink<TIn> streamSink = Stream.CreateSink<TIn>();

        IListener listener = build(streamSink).Listen(static _ =>
        {
        });

        // The first sends make the spare queues of the transaction and compile the code.
        for (int i = 0; i < sends; i++)
        {
            streamSink.Send(value);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < sends; i++)
        {
            streamSink.Send(value);
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        listener.Dispose();

        return bytes / sends;
    }
#endif

    [Test]
    public async Task TestLoopStream()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        (Stream<int> loopStream, Stream<int> outStream, Stream<int> mergedStream) =
            Stream.Loop<int>()
                .WithCaptures(sbLocal =>
                {
                    Stream<int> scLocalStream =
                        streamSink.Map(static x => x % 10).Merge(stream2: sbLocal, f: static (x, y) => x * y);

                    Stream<int> sbOutStream = streamSink.Map(static x => x / 10).Filter(static x => x != 0);
                    return (Stream: sbOutStream, Captures: (sbLocal.AsStream(), sbOutStream, scLocalStream));
                })
                .Captures;

        List<int> @out = [];
        List<int> out2 = [];
        List<int> out3 = [];
        IListener listener = loopStream.Listen(@out.Add);
        IListener secondListener = outStream.Listen(out2.Add);
        IListener thirdListener = mergedStream.Listen(out3.Add);
        streamSink.Send(2);
        streamSink.Send(52);
        thirdListener.Dispose();
        secondListener.Dispose();
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
        await Assert.That(out2).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
        await Assert.That(out3).IsEquivalentTo(expected: [2, 10], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestLoopCell()
    {
        CellSink<int> cellSink = Cell.CreateSink(22);

        (Cell<int> loopCell, Cell<int> outCell, Cell<int> liftedCell) =
            Cell.Loop<int>()
                .WithCaptures(cbLocal =>
                {
                    Cell<int> ccLocalCell =
                        cellSink.Map(static x => x % 10).Lift(cell2: cbLocal, f: static (x, y) => x * y);

                    Cell<int> cbOutCell = cellSink.Map(static x => x / 10);
                    return (Cell: cbOutCell, Captures: (cbLocal.AsCell(), cbOutCell, ccLocalCell));
                })
                .Captures;

        List<int> @out = [];
        List<int> out2 = [];
        List<int> out3 = [];
        IListener listener = loopCell.Listen(@out.Add);
        IListener secondListener = outCell.Listen(out2.Add);
        IListener thirdListener = liftedCell.Listen(out3.Add);
        cellSink.Send(2);
        cellSink.Send(52);
        thirdListener.Dispose();
        secondListener.Dispose();
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [2, 0, 5], ordering: CollectionOrdering.Matching);
        await Assert.That(out2).IsEquivalentTo(expected: [2, 0, 5], ordering: CollectionOrdering.Matching);
        await Assert.That(out3).IsEquivalentTo(expected: [4, 0, 10], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestGate()
    {
        StreamSink<char?> streamSink = Stream.CreateSink<char?>();
        BehaviorSink<bool> cGateBehaviorSink = Behavior.CreateSink(true);
        List<char?> @out = [];
        IListener listener = streamSink.Gate(cGateBehaviorSink).Listen(@out.Add);
        streamSink.Send('H');
        cGateBehaviorSink.Send(false);
        streamSink.Send('O');
        cGateBehaviorSink.Send(true);
        streamSink.Send('I');
        listener.Dispose();

        // char?[] rather than char[]: this collection holds char?, and TUnit compares element
        // types where NUnit coerced them.
        await Assert.That(@out)
            .IsEquivalentTo(expected: new char?[] { 'H', 'I' }, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCalm()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];
        IListener listener = streamSink.Calm().Listen(@out.Add);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(4);
        streamSink.Send(2);
        streamSink.Send(4);
        streamSink.Send(4);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(4);
        streamSink.Send(2);
        streamSink.Send(4);
        streamSink.Send(4);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(4);
        streamSink.Send(2);
        streamSink.Send(4);
        streamSink.Send(4);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(4);
        streamSink.Send(2);
        streamSink.Send(4);
        streamSink.Send(4);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(4);
        streamSink.Send(2);
        streamSink.Send(4);
        streamSink.Send(4);
        streamSink.Send(2);
        streamSink.Send(2);
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(
                expected: [2, 4, 2, 4, 2, 4, 2, 4, 2, 4, 2, 4, 2, 4, 2, 4, 2, 4, 2, 4, 2],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCalm2()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];
        IListener listener = streamSink.Calm().Listen(@out.Add);
        streamSink.Send(2);
        streamSink.Send(4);
        streamSink.Send(2);
        streamSink.Send(4);
        streamSink.Send(4);
        streamSink.Send(2);
        streamSink.Send(2);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [2, 4, 2, 4, 2], ordering: CollectionOrdering.Matching);
    }

    // Calm remembers the last value it let through, and that memory has to survive the end of a
    // transaction. The existing Calm tests only send out of one. Thus, they never use a firing
    // that comes from some sources in one transaction. They also never test if the
    // remembered value that committed at the end of one transaction is what the next one compares
    // against. The test checks the two here. The cell suppresses the second transaction only when
    // the first committed correctly, and the fourth only when the third did.
    [Test]
    public async Task TestCalmRemembersAcrossTransactions()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        Stream<int> mergedStream = firstStreamSink.Merge(stream2: secondStreamSink, f: static (x, y) => x + y);

        List<int> @out = [];
        IListener listener = mergedStream.Calm().Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(1);
        });

        // 2 again, from one source this time. The cell must suppress it.
        firstStreamSink.Send(2);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(2);
        });

        // 3 again - suppressed.
        firstStreamSink.Send(3);

        secondStreamSink.Send(4);

        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [2, 3, 4], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestCollect()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        Stream<int> sumStream =
            streamSink.Collect(
                initialState: (Value: 100, Test: true),
                f: static (a, s) =>
                {
                    int outputValue = s.Value + (s.Test ? a * 3 : a);
                    return (ReturnValue: outputValue, State: (Value: outputValue, Test: outputValue % 2 == 0));
                });

        IListener listener = sumStream.Listen(@out.Add);
        streamSink.Send(5);
        streamSink.Send(7);
        streamSink.Send(1);
        streamSink.Send(2);
        streamSink.Send(3);
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: [115, 122, 125, 127, 130], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestAccum()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];
        Cell<int> sumCell = streamSink.Accum(initialState: 100, f: static (a, s) => a + s);
        IListener listener = sumCell.Listen(@out.Add);
        streamSink.Send(5);
        streamSink.Send(7);
        streamSink.Send(1);
        streamSink.Send(2);
        streamSink.Send(3);
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: [100, 105, 112, 113, 115, 118], ordering: CollectionOrdering.Matching);
    }

    // Collect carries state between firings, and that state has to survive the end of a
    // transaction. TestCollect only sends out of one. Thus, it never covers a firing that comes
    // from some sources in one transaction. It also never tests if the state that
    // committed at the end of one transaction is what the next one folds over. The count in the
    // state shows the two: it can only get to 3 when each transaction committed.
    [Test]
    public async Task TestCollectStateSurvivesTransactions()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        Stream<int> mergedStream = firstStreamSink.Merge(stream2: secondStreamSink, f: static (x, y) => x + y);

        List<string> @out = [];

        IListener listener =
            mergedStream
                .Collect(
                    initialState: (Total: 0, Count: 0),
                    f: static (v, s) =>
                        (ReturnValue: s.Total + v + "/" + (s.Count + 1),
                            State: (Total: s.Total + v, Count: s.Count + 1)))
                .Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(2);
        });

        firstStreamSink.Send(10);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(1);
        });

        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: ["3/1", "13/2", "15/3"], ordering: CollectionOrdering.Matching);
    }

    // Accum shares Collect's state carrying, so the same boundary applies to it.
    [Test]
    public async Task TestAccumStateSurvivesTransactions()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        Stream<int> mergedStream = firstStreamSink.Merge(stream2: secondStreamSink, f: static (x, y) => x + y);

        List<int> @out = [];
        IListener listener = mergedStream.Accum(initialState: 0, f: static (v, s) => s + v).Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(2);
        });

        firstStreamSink.Send(10);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(1);
        });

        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [0, 3, 13, 15], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestOnce()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        List<char> @out = [];
        IListener listener = streamSink.Once().Listen(@out.Add);
        streamSink.Send('A');
        streamSink.Send('B');
        streamSink.Send('C');
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ['A'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestHold()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        Cell<char> cell = streamSink.Hold(' ');
        List<char> @out = [];
        IListener listener = cell.Listen(@out.Add);
        streamSink.Send('C');
        streamSink.Send('B');
        streamSink.Send('A');
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [' ', 'C', 'B', 'A'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestHoldImplicitDelay()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        Cell<char> cell = streamSink.Hold(' ');
        List<char> @out = [];
        IListener listener = streamSink.Snapshot(cell).Listen(@out.Add);
        streamSink.Send('C');
        streamSink.Send('B');
        streamSink.Send('A');
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [' ', 'C', 'B'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestDefer()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        Cell<char> cell = streamSink.Hold(' ');
        List<char> @out = [];
        IListener listener = Operational.Defer(streamSink).Snapshot(cell).Listen(@out.Add);
        streamSink.Send('C');
        streamSink.Send('B');
        streamSink.Send('A');
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ['C', 'B', 'A'], ordering: CollectionOrdering.Matching);
    }

    // A handler starts a listener on a snapshot late in a transaction. The snapshot must read the
    // value of the cell from before the transaction. The trigger fires in an earlier transaction
    // first. Without that firing, the test does not fail when the snapshot reads the new value.
    [Test]
    public async Task SnapshotForALateListenerReadsTheCellFromBeforeTheTransaction()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> triggerStreamSink = Stream.CreateSink<int>();
        Cell<int> heldCell = sourceStreamSink.Hold(0);
        Stream<int> snapshotStream = triggerStreamSink.Snapshot(cell: heldCell, f: static (trigger, held) => trigger * 10 + held);
        List<int> seen = [];
        List<IListener> late = [];
        triggerStreamSink.Send(4);

        IListener firstListener = sourceStreamSink.Listen(_ =>
        {
            if (late.Count == 0)
            {
                late.Add(snapshotStream.Listen(seen.Add));
            }
        });

        Transaction.RunVoid(() =>
        {
            sourceStreamSink.Send(3);
            triggerStreamSink.Send(1);
        });

        firstListener.Dispose();
        late.ForEach(static listener => listener.Dispose());
        await Assert.That(late).Count().IsEqualTo(1);
        await Assert.That(seen).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestSnapshotLatestNoImplicitDelay()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        Cell<char> cell = streamSink.Hold(' ');
        List<char> @out = [];
        IListener listener = streamSink.SnapshotLatest(cell).Listen(@out.Add);
        streamSink.Send('C');
        streamSink.Send('B');
        streamSink.Send('A');
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ['C', 'B', 'A'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestSnapshotLatestSimultaneousUpdate()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        List<string> snapshot = [];
        List<string> latest = [];

        IListener firstListener =
            firstCellSink.Updates().Snapshot(cell: secondCellSink, f: static (a, b) => $"{a},{b}").Listen(snapshot.Add);

        IListener secondListener =
            firstCellSink.Updates()
                .SnapshotLatest(cell: secondCellSink, f: static (a, b) => $"{a},{b}")
                .Listen(latest.Add);

        // The cell updates after the stream fires.
        Transaction.RunVoid(() =>
        {
            firstCellSink.Send(2);
            secondCellSink.Send(20);
        });

        // The cell updates before the stream fires.
        Transaction.RunVoid(() =>
        {
            secondCellSink.Send(30);
            firstCellSink.Send(3);
        });

        // Only the cell updates. This gives no firing.
        secondCellSink.Send(40);

        // Only the stream fires. This gives the current value of the cell.
        firstCellSink.Send(4);

        firstListener.Dispose();
        secondListener.Dispose();

        await Assert.That(snapshot)
            .IsEquivalentTo(expected: ["2,10", "3,20", "4,40"], ordering: CollectionOrdering.Matching);

        await Assert.That(latest)
            .IsEquivalentTo(expected: ["2,20", "3,30", "4,40"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestSnapshotLatestMatchesLiftAndMerge()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(0);
        CellSink<int> secondCellSink = Cell.CreateSink(0);
        List<string> expected = [];
        List<string> actual = [];

        IListener firstListener =
            Reference(firstCell: firstCellSink, secondCell: secondCellSink, f: static (a, b) => $"{a},{b}")
                .Listen(expected.Add);

        IListener secondListener =
            firstCellSink.Updates()
                .SnapshotLatest(cell: secondCellSink, f: static (a, b) => $"{a},{b}")
                .Listen(actual.Add);

        Random random = new(1234);

        for (int i = 1; i <= 500; i++)
        {
            int value = i;

            // 0 updates firstCellSink, 1 updates secondCellSink, 2 updates firstCellSink then
            // secondCellSink, and 3 updates secondCellSink then firstCellSink.
            int choice = random.Next(4);

            Transaction.RunVoid(() =>
            {
                if (choice is 0 or 2)
                {
                    firstCellSink.Send(value);
                }

                if (choice is 1 or 2 or 3)
                {
                    secondCellSink.Send(-value);
                }

                if (choice is 3)
                {
                    firstCellSink.Send(value);
                }
            });
        }

        firstListener.Dispose();
        secondListener.Dispose();

        await Assert.That(actual.Count).IsGreaterThan(0);
        await Assert.That(actual).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);

        return;

        // Before SnapshotLatest, this composition gave this result. The lifted cell fires
        // in each transaction that updates an input, with the new values. The merge keeps only the
        // transactions in which firstCell also fires.
        static Stream<string> Reference(Cell<int> firstCell, Cell<int> secondCell, Func<int, int, string> f) =>
            firstCell.Updates()
                .Map(static _ => (fromC1: true, value: string.Empty))
                .Merge(
                    stream2: firstCell.Lift(cell2: secondCell, f: f)
                        .Updates()
                        .Map(static v => (fromC1: false, value: v)),
                    f: static (_, r) => r with { fromC1 = true })
                .Filter(static t => t.fromC1)
                .Map(static t => t.value);
    }

    [Test]
    public async Task TestSnapshotLatestManyMatchesLift()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> firstCellSink = Cell.CreateSink(0);
        CellSink<int> secondCellSink = Cell.CreateSink(0);
        CellSink<int> thirdCellSink = Cell.CreateSink(0);
        CellSink<int> fourthCellSink = Cell.CreateSink(0);
        CellSink<int> fifthCellSink = Cell.CreateSink(0);
        List<IListener> listeners = [];

        // This test compares each overload with the one-cell overload on a lifted cell of the same
        // inputs. TestSnapshotLatestMatchesLiftAndMerge compares the one-cell overload with the Lift and
        // Merge composition. The behavior overloads get the same cells as behaviors.
        List<string> lift2 =
            ListenTo(
                streamSink.SnapshotLatest(
                    cell: firstCellSink.Lift(cell2: secondCellSink, f: static (v1, v2) => $"{v1},{v2}"),
                    f: static (a, v) => $"{a}:{v}"));

        List<string> actual2 = ListenTo(streamSink.SnapshotLatest(cell1: firstCellSink, cell2: secondCellSink, f: static (a, v1, v2) => $"{a}:{v1},{v2}"));

        List<string> actual2B =
            ListenTo(
                streamSink.SnapshotLatest(
                    behavior1: firstCellSink.AsBehavior(),
                    behavior2: secondCellSink.AsBehavior(),
                    f: static (a, v1, v2) => $"{a}:{v1},{v2}"));

        List<string> lift3 =
            ListenTo(
                streamSink.SnapshotLatest(
                    cell: firstCellSink.Lift(
                        cell2: secondCellSink,
                        cell3: thirdCellSink,
                        f: static (v1, v2, v3) => $"{v1},{v2},{v3}"),
                    f: static (a, v) => $"{a}:{v}"));

        List<string> actual3 =
            ListenTo(streamSink.SnapshotLatest(cell1: firstCellSink, cell2: secondCellSink, cell3: thirdCellSink, f: static (a, v1, v2, v3) => $"{a}:{v1},{v2},{v3}"));

        List<string> actual3B =
            ListenTo(
                streamSink.SnapshotLatest(
                    behavior1: firstCellSink.AsBehavior(),
                    behavior2: secondCellSink.AsBehavior(),
                    behavior3: thirdCellSink.AsBehavior(),
                    f: static (a, v1, v2, v3) => $"{a}:{v1},{v2},{v3}"));

        List<string> lift4 =
            ListenTo(
                streamSink.SnapshotLatest(
                    cell: firstCellSink.Lift(cell2: secondCellSink, cell3: thirdCellSink, cell4: fourthCellSink, f: static (v1, v2, v3, v4) => $"{v1},{v2},{v3},{v4}"),
                    f: static (a, v) => $"{a}:{v}"));

        List<string> actual4 =
            ListenTo(
                streamSink.SnapshotLatest(
                    cell1: firstCellSink,
                    cell2: secondCellSink,
                    cell3: thirdCellSink,
                    cell4: fourthCellSink,
                    f: static (a, v1, v2, v3, v4) => $"{a}:{v1},{v2},{v3},{v4}"));

        List<string> actual4B =
            ListenTo(
                streamSink.SnapshotLatest(
                    behavior1: firstCellSink.AsBehavior(),
                    behavior2: secondCellSink.AsBehavior(),
                    behavior3: thirdCellSink.AsBehavior(),
                    behavior4: fourthCellSink.AsBehavior(),
                    f: static (a, v1, v2, v3, v4) => $"{a}:{v1},{v2},{v3},{v4}"));

        List<string> lift5 =
            ListenTo(
                streamSink.SnapshotLatest(
                    cell: firstCellSink.Lift(
                        cell2: secondCellSink,
                        cell3: thirdCellSink,
                        cell4: fourthCellSink,
                        cell5: fifthCellSink,
                        f: static (v1, v2, v3, v4, v5) => $"{v1},{v2},{v3},{v4},{v5}"),
                    f: static (a, v) => $"{a}:{v}"));

        List<string> actual5 =
            ListenTo(
                streamSink.SnapshotLatest(
                    cell1: firstCellSink,
                    cell2: secondCellSink,
                    cell3: thirdCellSink,
                    cell4: fourthCellSink,
                    cell5: fifthCellSink,
                    f: static (a, v1, v2, v3, v4, v5) => $"{a}:{v1},{v2},{v3},{v4},{v5}"));

        List<string> actual5B =
            ListenTo(
                streamSink.SnapshotLatest(
                    behavior1: firstCellSink.AsBehavior(),
                    behavior2: secondCellSink.AsBehavior(),
                    behavior3: thirdCellSink.AsBehavior(),
                    behavior4: fourthCellSink.AsBehavior(),
                    behavior5: fifthCellSink.AsBehavior(),
                    f: static (a, v1, v2, v3, v4, v5) => $"{a}:{v1},{v2},{v3},{v4},{v5}"));

        IReadOnlyList<Action<int>> sends =
        [
            streamSink.Send,
            firstCellSink.Send,
            secondCellSink.Send,
            thirdCellSink.Send,
            fourthCellSink.Send,
            fifthCellSink.Send
        ];

        Random random = new(5678);

        for (int i = 1; i <= 500; i++)
        {
            // Each input gets a value in this transaction if random.Next(2) gives 0, in a random
            // sequence. Each value is different. Thus, a value in an incorrect position gives a
            // different string.
            int[] order = [.. Enumerable.Range(start: 0, count: sends.Count).OrderBy(_ => random.Next())];
            bool[] send = [.. order.Select(_ => random.Next(2) == 0)];
            int transaction = i;

            Transaction.RunVoid(() =>
            {
                for (int k = 0; k < order.Length; k++)
                {
                    if (send[k])
                    {
                        sends[order[k]](transaction * 10 + order[k]);
                    }
                }
            });
        }

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(lift5.Count).IsGreaterThan(0);
        await Assert.That(actual2).IsEquivalentTo(expected: lift2, ordering: CollectionOrdering.Matching);
        await Assert.That(actual2B).IsEquivalentTo(expected: lift2, ordering: CollectionOrdering.Matching);
        await Assert.That(actual3).IsEquivalentTo(expected: lift3, ordering: CollectionOrdering.Matching);
        await Assert.That(actual3B).IsEquivalentTo(expected: lift3, ordering: CollectionOrdering.Matching);
        await Assert.That(actual4).IsEquivalentTo(expected: lift4, ordering: CollectionOrdering.Matching);
        await Assert.That(actual4B).IsEquivalentTo(expected: lift4, ordering: CollectionOrdering.Matching);
        await Assert.That(actual5).IsEquivalentTo(expected: lift5, ordering: CollectionOrdering.Matching);
        await Assert.That(actual5B).IsEquivalentTo(expected: lift5, ordering: CollectionOrdering.Matching);

        return;

        List<string> ListenTo(Stream<string> stream)
        {
            List<string> @out = [];
            listeners.Add(stream.Listen(@out.Add));
            return @out;
        }
    }

    [Test]
    public async Task TestMergeTwoTypes()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<string> secondStreamSink = Stream.CreateSink<string>();
        List<(Maybe<int>, Maybe<string>)> @out = [];
        IListener listener = firstStreamSink.Merge(secondStreamSink).Listen(@out.Add);

        firstStreamSink.Send(1);
        secondStreamSink.Send("a");

        Transaction.RunVoid(() =>
        {
            secondStreamSink.Send("b");
            firstStreamSink.Send(2);
        });

        // A transaction in which no input fires gives no firing.
        Transaction.RunVoid(static () =>
        {
        });

        listener.Dispose();

        List<(Maybe<int>, Maybe<string>)> expected =
        [
            (Maybe.Some(1), Maybe<string>.None),
            (Maybe<int>.None, Maybe.Some("a")),
            (Maybe.Some(2), Maybe.Some("b"))
        ];

        await Assert.That(@out).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestMergeManyTypesMatchesMapAndMerge()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<string> secondStreamSink = Stream.CreateSink<string>();
        StreamSink<char> thirdStreamSink = Stream.CreateSink<char>();
        StreamSink<long> fourthStreamSink = Stream.CreateSink<long>();
        List<IListener> listeners = [];

        // The reference maps each stream to a tuple that has a value only in its own element. The
        // same-type Merge puts simultaneous tuples together, and each element gets the value that
        // one of the two tuples has.
        List<(Maybe<int>, Maybe<string>)> expected2 =
            ListenTo(
                firstStreamSink.Map(static a => (Maybe.Some(a), Maybe<string>.None))
                    .Merge(
                        stream2: secondStreamSink.Map(static b => (Maybe<int>.None, Maybe.Some(b))),
                        f: static (l, r) => (l.Item1.OrElse(r.Item1), l.Item2.OrElse(r.Item2))));

        List<(Maybe<int>, Maybe<string>)> merge2 = ListenTo(firstStreamSink.Merge(secondStreamSink));

        List<(Maybe<int>, Maybe<string>, Maybe<char>)> expected3 =
            ListenTo(
                firstStreamSink.Map(static a => (Maybe.Some(a), Maybe<string>.None, Maybe<char>.None))
                    .Merge(
                        stream2: secondStreamSink.Map(static b => (Maybe<int>.None, Maybe.Some(b), Maybe<char>.None)),
                        f: Combine3)
                    .Merge(
                        stream2: thirdStreamSink.Map(static c => (Maybe<int>.None, Maybe<string>.None, Maybe.Some(c))),
                        f: Combine3));

        List<(Maybe<int>, Maybe<string>, Maybe<char>)> merge3 =
            ListenTo(firstStreamSink.Merge(stream2: secondStreamSink, s3: thirdStreamSink));

        List<(Maybe<int>, Maybe<string>, Maybe<char>, Maybe<long>)> expected4 =
            ListenTo(
                firstStreamSink.Map(static a => (Maybe.Some(a), Maybe<string>.None, Maybe<char>.None, Maybe<long>.None))
                    .Merge(
                        stream2: secondStreamSink.Map(static b => (Maybe<int>.None, Maybe.Some(b), Maybe<char>.None, Maybe<long>.None)),
                        f: Combine4)
                    .Merge(
                        stream2: thirdStreamSink.Map(static c => (Maybe<int>.None, Maybe<string>.None, Maybe.Some(c), Maybe<long>.None)),
                        f: Combine4)
                    .Merge(
                        stream2: fourthStreamSink.Map(static d => (Maybe<int>.None, Maybe<string>.None, Maybe<char>.None, Maybe.Some(d))),
                        f: Combine4));

        List<(Maybe<int>, Maybe<string>, Maybe<char>, Maybe<long>)> merge4 =
            ListenTo(firstStreamSink.Merge(stream2: secondStreamSink, s3: thirdStreamSink, s4: fourthStreamSink));

        IReadOnlyList<Action<int>> sends =
        [
            firstStreamSink.Send,
            v => secondStreamSink.Send($"s{v}"),
            v => thirdStreamSink.Send((char)('a' + v % 26)),
            v => fourthStreamSink.Send(v * 1000L)
        ];

        Random random = new(4321);

        for (int i = 1; i <= 500; i++)
        {
            // Each input fires in this transaction if random.Next(2) gives 0, in a random sequence.
            // The values change with each transaction. Thus, a value that stays from an earlier
            // transaction gives a different tuple.
            int[] order = [.. Enumerable.Range(start: 0, count: sends.Count).OrderBy(_ => random.Next())];
            bool[] send = [.. order.Select(_ => random.Next(2) == 0)];
            int transaction = i;

            Transaction.RunVoid(() =>
            {
                for (int k = 0; k < order.Length; k++)
                {
                    if (send[k])
                    {
                        sends[order[k]](transaction * 10 + order[k]);
                    }
                }
            });
        }

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(expected4.Count).IsGreaterThan(0);
        await Assert.That(merge2).IsEquivalentTo(expected: expected2, ordering: CollectionOrdering.Matching);
        await Assert.That(merge3).IsEquivalentTo(expected: expected3, ordering: CollectionOrdering.Matching);
        await Assert.That(merge4).IsEquivalentTo(expected: expected4, ordering: CollectionOrdering.Matching);

        return;

        static (Maybe<int>, Maybe<string>, Maybe<char>) Combine3(
            (Maybe<int>, Maybe<string>, Maybe<char>) l,
            (Maybe<int>, Maybe<string>, Maybe<char>) r) =>
            (l.Item1.OrElse(r.Item1), l.Item2.OrElse(r.Item2), l.Item3.OrElse(r.Item3));

        static (Maybe<int>, Maybe<string>, Maybe<char>, Maybe<long>) Combine4(
            (Maybe<int>, Maybe<string>, Maybe<char>, Maybe<long>) l,
            (Maybe<int>, Maybe<string>, Maybe<char>, Maybe<long>) r) =>
        (
            l.Item1.OrElse(r.Item1),
            l.Item2.OrElse(r.Item2),
            l.Item3.OrElse(r.Item3),
            l.Item4.OrElse(r.Item4));

        List<TOut> ListenTo<TOut>(Stream<TOut> stream)
        {
            List<TOut> @out = [];
            listeners.Add(stream.Listen(@out.Add));
            return @out;
        }
    }

    // The comparer and the function each say which value is the same as the last value that the
    // stream sent. Under the function, 4 is far enough from 1, the last value sent, although it is
    // near 3, the last value received.
    [Test]
    public async Task CalmWithAComparerOrAFunctionDropsTheValuesThatItFindsEqual()
    {
        StreamSink<string> wordsStreamSink = Stream.CreateSink<string>();
        StreamSink<int> numbersStreamSink = Stream.CreateSink<int>();
        List<string> calmWords = [];
        List<int> calmNumbers = [];

        using IListener wordListener =
            wordsStreamSink.Calm(comparer: StringComparer.OrdinalIgnoreCase).Listen(calmWords.Add);

        using IListener numberListener =
            numbersStreamSink.Calm(areEqual: static (a, b) => Math.Abs(a - b) < 3).Listen(calmNumbers.Add);

        wordsStreamSink.Send("a");
        wordsStreamSink.Send("A");
        wordsStreamSink.Send("b");
        wordsStreamSink.Send("B");
        wordsStreamSink.Send("a");

        numbersStreamSink.Send(1);
        numbersStreamSink.Send(2);
        numbersStreamSink.Send(3);
        numbersStreamSink.Send(4);
        numbersStreamSink.Send(8);
        numbersStreamSink.Send(9);
        numbersStreamSink.Send(1);

        await Assert.That(calmWords).IsEquivalentTo(expected: ["a", "b", "a"], ordering: CollectionOrdering.Matching);
        await Assert.That(calmNumbers).IsEquivalentTo(expected: [1, 4, 8, 1], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestWideOverloadsMatchALiftOfAList()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(2);
        CellSink<int> thirdCellSink = Cell.CreateSink(3);
        CellSink<int> fourthCellSink = Cell.CreateSink(4);
        CellSink<int> fifthCellSink = Cell.CreateSink(5);
        CellSink<int> sixthCellSink = Cell.CreateSink(6);
        CellSink<int> seventhCellSink = Cell.CreateSink(7);
        CellSink<int> eighthCellSink = Cell.CreateSink(8);

        IReadOnlyList<Cell<int>> cells =
        [
            firstCellSink,
            secondCellSink,
            thirdCellSink,
            fourthCellSink,
            fifthCellSink,
            sixthCellSink,
            seventhCellSink,
            eighthCellSink
        ];

        Behavior<int> firstBehavior = firstCellSink.AsBehavior();
        Behavior<int> secondBehavior = secondCellSink.AsBehavior();
        Behavior<int> thirdBehavior = thirdCellSink.AsBehavior();
        Behavior<int> fourthBehavior = fourthCellSink.AsBehavior();
        Behavior<int> fifthBehavior = fifthCellSink.AsBehavior();
        Behavior<int> sixthBehavior = sixthCellSink.AsBehavior();
        Behavior<int> seventhBehavior = seventhCellSink.AsBehavior();
        Behavior<int> eighthBehavior = eighthCellSink.AsBehavior();

        IReadOnlyList<Behavior<int>> behaviors =
        [
            firstBehavior,
            secondBehavior,
            thirdBehavior,
            fourthBehavior,
            fifthBehavior,
            sixthBehavior,
            seventhBehavior,
            eighthBehavior
        ];

        List<IListener> listeners = [];
        List<(string name, List<string> actual, List<string> expected)> checks = [];

        // Each reference is the Lift of a list of the first cells or behaviors. That Lift has one form
        // for each count. Thus, the references do not use the overloads that this test examines. A
        // lifted behavior has no stream of its own, thus SnapshotLatest on s reads it in each
        // transaction. Snapshot on s reads the initial value of a lifted cell until an input updates,
        // and each input starts with a different value.
        Cell<string> lift6Cell =
            firstCellSink.Lift(
                cell2: secondCellSink,
                cell3: thirdCellSink,
                cell4: fourthCellSink,
                cell5: fifthCellSink,
                cell6: sixthCellSink,
                f: static (v1, v2, v3, v4, v5, v6) => Join(v1, v2, v3, v4, v5, v6));

        Check(
            name: "Updates of a Lift of six cells",
            actualStream: lift6Cell.Updates(),
            expectedStream: LiftCells(6).Updates());

        Check(
            name: "Snapshot of a Lift of six cells",
            actualStream: streamSink.Snapshot(lift6Cell),
            expectedStream: streamSink.Snapshot(LiftCells(6)));

        Cell<string> lift7Cell =
            firstCellSink.Lift(
                cell2: secondCellSink,
                cell3: thirdCellSink,
                cell4: fourthCellSink,
                cell5: fifthCellSink,
                cell6: sixthCellSink,
                cell7: seventhCellSink,
                f: static (v1, v2, v3, v4, v5, v6, v7) => Join(v1, v2, v3, v4, v5, v6, v7));

        Check(
            name: "Updates of a Lift of seven cells",
            actualStream: lift7Cell.Updates(),
            expectedStream: LiftCells(7).Updates());

        Check(
            name: "Snapshot of a Lift of seven cells",
            actualStream: streamSink.Snapshot(lift7Cell),
            expectedStream: streamSink.Snapshot(LiftCells(7)));

        Cell<string> lift8Cell =
            firstCellSink.Lift(
                cell2: secondCellSink,
                cell3: thirdCellSink,
                cell4: fourthCellSink,
                cell5: fifthCellSink,
                cell6: sixthCellSink,
                cell7: seventhCellSink,
                cell8: eighthCellSink,
                f: static (v1, v2, v3, v4, v5, v6, v7, v8) => Join(v1, v2, v3, v4, v5, v6, v7, v8));

        Check(
            name: "Updates of a Lift of eight cells",
            actualStream: lift8Cell.Updates(),
            expectedStream: LiftCells(8).Updates());

        Check(
            name: "Snapshot of a Lift of eight cells",
            actualStream: streamSink.Snapshot(lift8Cell),
            expectedStream: streamSink.Snapshot(LiftCells(8)));

        Check(
            name: "Lift of three behaviors",
            actualStream: streamSink.SnapshotLatest(
                firstBehavior.Lift(
                    behavior2: secondBehavior,
                    behavior3: thirdBehavior,
                    f: static (v1, v2, v3) => Join(v1, v2, v3))),
            expectedStream: streamSink.SnapshotLatest(LiftBehaviors(3)));

        Check(
            name: "Lift of four behaviors",
            actualStream: streamSink.SnapshotLatest(
                firstBehavior.Lift(behavior2: secondBehavior, behavior3: thirdBehavior, behavior4: fourthBehavior, f: static (v1, v2, v3, v4) => Join(v1, v2, v3, v4))),
            expectedStream: streamSink.SnapshotLatest(LiftBehaviors(4)));

        Check(
            name: "Lift of five behaviors",
            actualStream: streamSink.SnapshotLatest(
                firstBehavior.Lift(
                    behavior2: secondBehavior,
                    behavior3: thirdBehavior,
                    behavior4: fourthBehavior,
                    behavior5: fifthBehavior,
                    f: static (v1, v2, v3, v4, v5) => Join(v1, v2, v3, v4, v5))),
            expectedStream: streamSink.SnapshotLatest(LiftBehaviors(5)));

        Check(
            name: "Lift of six behaviors",
            actualStream: streamSink.SnapshotLatest(
                firstBehavior.Lift(
                    behavior2: secondBehavior,
                    behavior3: thirdBehavior,
                    behavior4: fourthBehavior,
                    behavior5: fifthBehavior,
                    behavior6: sixthBehavior,
                    f: static (v1, v2, v3, v4, v5, v6) => Join(v1, v2, v3, v4, v5, v6))),
            expectedStream: streamSink.SnapshotLatest(LiftBehaviors(6)));

        // The list of all the behaviors is a read-only collection, thus it uses the overload for a
        // collection. The reference uses the overload for a sequence.
        Check(
            name: "Lift of a collection of behaviors",
            actualStream: streamSink.SnapshotLatest(
                behaviors.Lift(f: static values => string.Join(separator: ",", values: values))),
            expectedStream: streamSink.SnapshotLatest(LiftBehaviors(8)));

        Check(
            name: "Lift of seven behaviors",
            actualStream: streamSink.SnapshotLatest(
                firstBehavior.Lift(
                    behavior2: secondBehavior,
                    behavior3: thirdBehavior,
                    behavior4: fourthBehavior,
                    behavior5: fifthBehavior,
                    behavior6: sixthBehavior,
                    behavior7: seventhBehavior,
                    f: static (v1, v2, v3, v4, v5, v6, v7) => Join(v1, v2, v3, v4, v5, v6, v7))),
            expectedStream: streamSink.SnapshotLatest(LiftBehaviors(7)));

        Check(
            name: "Lift of eight behaviors",
            actualStream: streamSink.SnapshotLatest(
                firstBehavior.Lift(
                    behavior2: secondBehavior,
                    behavior3: thirdBehavior,
                    behavior4: fourthBehavior,
                    behavior5: fifthBehavior,
                    behavior6: sixthBehavior,
                    behavior7: seventhBehavior,
                    behavior8: eighthBehavior,
                    f: static (v1, v2, v3, v4, v5, v6, v7, v8) => Join(v1, v2, v3, v4, v5, v6, v7, v8))),
            expectedStream: streamSink.SnapshotLatest(LiftBehaviors(8)));

        Check(
            name: "Snapshot of three cells",
            actualStream: streamSink.Snapshot(
                cell1: firstCellSink,
                cell2: secondCellSink,
                cell3: thirdCellSink,
                f: static (a, v1, v2, v3) => $"{a}:{Join(v1, v2, v3)}"),
            expectedStream: streamSink.Snapshot(cell: LiftCells(3), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "Snapshot of four cells",
            actualStream: streamSink.Snapshot(
                cell1: firstCellSink,
                cell2: secondCellSink,
                cell3: thirdCellSink,
                cell4: fourthCellSink,
                f: static (a, v1, v2, v3, v4) => $"{a}:{Join(v1, v2, v3, v4)}"),
            expectedStream: streamSink.Snapshot(cell: LiftCells(4), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "Snapshot of one behavior with no function",
            actualStream: streamSink.Snapshot(LiftBehaviors(2)),
            expectedStream: streamSink.Snapshot(behavior: LiftBehaviors(2), f: static (_, v) => v));

        Check(
            name: "Snapshot of two behaviors",
            actualStream: streamSink.Snapshot(
                behavior1: firstBehavior,
                behavior2: secondBehavior,
                f: static (a, v1, v2) => $"{a}:{Join(v1, v2)}"),
            expectedStream: streamSink.Snapshot(behavior: LiftBehaviors(2), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "Snapshot of three behaviors",
            actualStream: streamSink.Snapshot(behavior1: firstBehavior, behavior2: secondBehavior, behavior3: thirdBehavior, f: static (a, v1, v2, v3) => $"{a}:{Join(v1, v2, v3)}"),
            expectedStream: streamSink.Snapshot(behavior: LiftBehaviors(3), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "Snapshot of four behaviors",
            actualStream: streamSink.Snapshot(
                behavior1: firstBehavior,
                behavior2: secondBehavior,
                behavior3: thirdBehavior,
                behavior4: fourthBehavior,
                f: static (a, v1, v2, v3, v4) => $"{a}:{Join(v1, v2, v3, v4)}"),
            expectedStream: streamSink.Snapshot(behavior: LiftBehaviors(4), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "Snapshot of five cells",
            actualStream: streamSink.Snapshot(
                cell1: firstCellSink,
                cell2: secondCellSink,
                cell3: thirdCellSink,
                cell4: fourthCellSink,
                cell5: fifthCellSink,
                f: static (a, v1, v2, v3, v4, v5) => $"{a}:{Join(v1, v2, v3, v4, v5)}"),
            expectedStream: streamSink.Snapshot(cell: LiftCells(5), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "Snapshot of five behaviors",
            actualStream: streamSink.Snapshot(
                behavior1: firstBehavior,
                behavior2: secondBehavior,
                behavior3: thirdBehavior,
                behavior4: fourthBehavior,
                behavior5: fifthBehavior,
                f: static (a, v1, v2, v3, v4, v5) => $"{a}:{Join(v1, v2, v3, v4, v5)}"),
            expectedStream: streamSink.Snapshot(behavior: LiftBehaviors(5), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "Snapshot of six cells",
            actualStream: streamSink.Snapshot(
                cell1: firstCellSink,
                cell2: secondCellSink,
                cell3: thirdCellSink,
                cell4: fourthCellSink,
                cell5: fifthCellSink,
                cell6: sixthCellSink,
                f: static (a, v1, v2, v3, v4, v5, v6) => $"{a}:{Join(v1, v2, v3, v4, v5, v6)}"),
            expectedStream: streamSink.Snapshot(cell: LiftCells(6), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "Snapshot of six behaviors",
            actualStream: streamSink.Snapshot(
                behavior1: firstBehavior,
                behavior2: secondBehavior,
                behavior3: thirdBehavior,
                behavior4: fourthBehavior,
                behavior5: fifthBehavior,
                behavior6: sixthBehavior,
                f: static (a, v1, v2, v3, v4, v5, v6) => $"{a}:{Join(v1, v2, v3, v4, v5, v6)}"),
            expectedStream: streamSink.Snapshot(behavior: LiftBehaviors(6), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "Snapshot of seven cells",
            actualStream: streamSink.Snapshot(
                cell1: firstCellSink,
                cell2: secondCellSink,
                cell3: thirdCellSink,
                cell4: fourthCellSink,
                cell5: fifthCellSink,
                cell6: sixthCellSink,
                cell7: seventhCellSink,
                f: static (a, v1, v2, v3, v4, v5, v6, v7) => $"{a}:{Join(v1, v2, v3, v4, v5, v6, v7)}"),
            expectedStream: streamSink.Snapshot(cell: LiftCells(7), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "Snapshot of seven behaviors",
            actualStream: streamSink.Snapshot(
                behavior1: firstBehavior,
                behavior2: secondBehavior,
                behavior3: thirdBehavior,
                behavior4: fourthBehavior,
                behavior5: fifthBehavior,
                behavior6: sixthBehavior,
                behavior7: seventhBehavior,
                f: static (a, v1, v2, v3, v4, v5, v6, v7) => $"{a}:{Join(v1, v2, v3, v4, v5, v6, v7)}"),
            expectedStream: streamSink.Snapshot(behavior: LiftBehaviors(7), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "Snapshot of eight cells",
            actualStream: streamSink.Snapshot(
                cell1: firstCellSink,
                cell2: secondCellSink,
                cell3: thirdCellSink,
                cell4: fourthCellSink,
                cell5: fifthCellSink,
                cell6: sixthCellSink,
                cell7: seventhCellSink,
                cell8: eighthCellSink,
                f: static (a, v1, v2, v3, v4, v5, v6, v7, v8) => $"{a}:{Join(v1, v2, v3, v4, v5, v6, v7, v8)}"),
            expectedStream: streamSink.Snapshot(cell: LiftCells(8), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "Snapshot of eight behaviors",
            actualStream: streamSink.Snapshot(
                behavior1: firstBehavior,
                behavior2: secondBehavior,
                behavior3: thirdBehavior,
                behavior4: fourthBehavior,
                behavior5: fifthBehavior,
                behavior6: sixthBehavior,
                behavior7: seventhBehavior,
                behavior8: eighthBehavior,
                f: static (a, v1, v2, v3, v4, v5, v6, v7, v8) => $"{a}:{Join(v1, v2, v3, v4, v5, v6, v7, v8)}"),
            expectedStream: streamSink.Snapshot(behavior: LiftBehaviors(8), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "SnapshotLatest of six cells",
            actualStream: streamSink.SnapshotLatest(
                cell1: firstCellSink,
                cell2: secondCellSink,
                cell3: thirdCellSink,
                cell4: fourthCellSink,
                cell5: fifthCellSink,
                cell6: sixthCellSink,
                f: static (a, v1, v2, v3, v4, v5, v6) => $"{a}:{Join(v1, v2, v3, v4, v5, v6)}"),
            expectedStream: streamSink.SnapshotLatest(cell: LiftCells(6), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "SnapshotLatest of six behaviors",
            actualStream: streamSink.SnapshotLatest(
                behavior1: firstBehavior,
                behavior2: secondBehavior,
                behavior3: thirdBehavior,
                behavior4: fourthBehavior,
                behavior5: fifthBehavior,
                behavior6: sixthBehavior,
                f: static (a, v1, v2, v3, v4, v5, v6) => $"{a}:{Join(v1, v2, v3, v4, v5, v6)}"),
            expectedStream: streamSink.SnapshotLatest(behavior: LiftBehaviors(6), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "SnapshotLatest of seven cells",
            actualStream: streamSink.SnapshotLatest(
                cell1: firstCellSink,
                cell2: secondCellSink,
                cell3: thirdCellSink,
                cell4: fourthCellSink,
                cell5: fifthCellSink,
                cell6: sixthCellSink,
                cell7: seventhCellSink,
                f: static (a, v1, v2, v3, v4, v5, v6, v7) => $"{a}:{Join(v1, v2, v3, v4, v5, v6, v7)}"),
            expectedStream: streamSink.SnapshotLatest(cell: LiftCells(7), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "SnapshotLatest of seven behaviors",
            actualStream: streamSink.SnapshotLatest(
                behavior1: firstBehavior,
                behavior2: secondBehavior,
                behavior3: thirdBehavior,
                behavior4: fourthBehavior,
                behavior5: fifthBehavior,
                behavior6: sixthBehavior,
                behavior7: seventhBehavior,
                f: static (a, v1, v2, v3, v4, v5, v6, v7) => $"{a}:{Join(v1, v2, v3, v4, v5, v6, v7)}"),
            expectedStream: streamSink.SnapshotLatest(behavior: LiftBehaviors(7), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "SnapshotLatest of eight cells",
            actualStream: streamSink.SnapshotLatest(
                cell1: firstCellSink,
                cell2: secondCellSink,
                cell3: thirdCellSink,
                cell4: fourthCellSink,
                cell5: fifthCellSink,
                cell6: sixthCellSink,
                cell7: seventhCellSink,
                cell8: eighthCellSink,
                f: static (a, v1, v2, v3, v4, v5, v6, v7, v8) => $"{a}:{Join(v1, v2, v3, v4, v5, v6, v7, v8)}"),
            expectedStream: streamSink.SnapshotLatest(cell: LiftCells(8), f: static (a, v) => $"{a}:{v}"));

        Check(
            name: "SnapshotLatest of eight behaviors",
            actualStream: streamSink.SnapshotLatest(
                behavior1: firstBehavior,
                behavior2: secondBehavior,
                behavior3: thirdBehavior,
                behavior4: fourthBehavior,
                behavior5: fifthBehavior,
                behavior6: sixthBehavior,
                behavior7: seventhBehavior,
                behavior8: eighthBehavior,
                f: static (a, v1, v2, v3, v4, v5, v6, v7, v8) => $"{a}:{Join(v1, v2, v3, v4, v5, v6, v7, v8)}"),
            expectedStream: streamSink.SnapshotLatest(behavior: LiftBehaviors(8), f: static (a, v) => $"{a}:{v}"));

        IReadOnlyList<Action<int>> sends =
        [
            streamSink.Send,
            firstCellSink.Send,
            secondCellSink.Send,
            thirdCellSink.Send,
            fourthCellSink.Send,
            fifthCellSink.Send,
            sixthCellSink.Send,
            seventhCellSink.Send,
            eighthCellSink.Send
        ];

        Random random = new(8765);

        for (int i = 1; i <= 500; i++)
        {
            // Each input gets a value in this transaction if random.Next(2) gives 0, in a random
            // sequence. Each value is different. Thus, a value in an incorrect position gives a
            // different string.
            int[] order = [.. Enumerable.Range(start: 0, count: sends.Count).OrderBy(_ => random.Next())];
            bool[] send = [.. order.Select(_ => random.Next(2) == 0)];
            int transaction = i;

            Transaction.RunVoid(() =>
            {
                for (int k = 0; k < order.Length; k++)
                {
                    if (send[k])
                    {
                        sends[order[k]](transaction * 10 + order[k]);
                    }
                }
            });
        }

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        foreach ((string name, List<string> actual, List<string> expected) in checks)
        {
            await Assert.That(expected.Count).IsGreaterThan(0).Because(name);

            await Assert.That(actual)
                .IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching)
                .Because(name);
        }

        return;

        static string Join(params int[] values) => string.Join(separator: ",", values: values);

        Cell<string> LiftCells(int count) =>
            cells.Take(count).Lift(f: static values => string.Join(separator: ",", values: values));

        Behavior<string> LiftBehaviors(int count) =>
            behaviors.Take(count).Lift(f: static values => string.Join(separator: ",", values: values));

        void Check(string name, Stream<string> actualStream, Stream<string> expectedStream) =>
            checks.Add((name, ListenTo(actualStream), ListenTo(expectedStream)));

        List<string> ListenTo(Stream<string> stream)
        {
            List<string> @out = [];
            listeners.Add(stream.Listen(@out.Add));
            return @out;
        }
    }

    [Test]
    public async Task TestMergeFiveToEightTypesMatchesAMergeOfSlots()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<string> secondStreamSink = Stream.CreateSink<string>();
        StreamSink<char> thirdStreamSink = Stream.CreateSink<char>();
        StreamSink<long> fourthStreamSink = Stream.CreateSink<long>();
        StreamSink<bool> fifthStreamSink = Stream.CreateSink<bool>();
        StreamSink<short> sixthStreamSink = Stream.CreateSink<short>();
        StreamSink<byte> seventhStreamSink = Stream.CreateSink<byte>();
        StreamSink<uint> eighthStreamSink = Stream.CreateSink<uint>();
        List<IListener> listeners = [];

        // The reference gives each stream a list of slots with a value only in its own slot. The Merge
        // for streams of one type puts the slots of simultaneous lists together. That Merge has one
        // form for each count, thus the reference does not use the overloads that this test examines.
        IReadOnlyList<Stream<string>> texts =
        [
            firstStreamSink.Map(static v => $"{v}"),
            secondStreamSink.Map(static v => $"{v}"),
            thirdStreamSink.Map(static v => $"{v}"),
            fourthStreamSink.Map(static v => $"{v}"),
            fifthStreamSink.Map(static v => $"{v}"),
            sixthStreamSink.Map(static v => $"{v}"),
            seventhStreamSink.Map(static v => $"{v}"),
            eighthStreamSink.Map(static v => $"{v}")
        ];

        List<(string name, List<string> actual, List<string> expected)> checks =
        [
            (
                "Merge of five streams",
                ListenTo(
                    firstStreamSink.Merge(
                            stream2: secondStreamSink,
                            s3: thirdStreamSink,
                            s4: fourthStreamSink,
                            s5: fifthStreamSink)
                        .Map(static t =>
                            Show(
                                Slot(t.Item1),
                                Slot(t.Item2),
                                Slot(t.Item3),
                                Slot(t.Item4),
                                Slot(t.Item5)))),
                ListenTo(Reference(5))),
            (
                "Merge of six streams",
                ListenTo(
                    firstStreamSink.Merge(
                            stream2: secondStreamSink,
                            s3: thirdStreamSink,
                            s4: fourthStreamSink,
                            s5: fifthStreamSink,
                            s6: sixthStreamSink)
                        .Map(static t =>
                            Show(
                                Slot(t.Item1),
                                Slot(t.Item2),
                                Slot(t.Item3),
                                Slot(t.Item4),
                                Slot(t.Item5),
                                Slot(t.Item6)))),
                ListenTo(Reference(6))),
            (
                "Merge of seven streams",
                ListenTo(
                    firstStreamSink.Merge(
                            stream2: secondStreamSink,
                            s3: thirdStreamSink,
                            s4: fourthStreamSink,
                            s5: fifthStreamSink,
                            s6: sixthStreamSink,
                            s7: seventhStreamSink)
                        .Map(static t =>
                            Show(
                                Slot(t.Item1),
                                Slot(t.Item2),
                                Slot(t.Item3),
                                Slot(t.Item4),
                                Slot(t.Item5),
                                Slot(t.Item6),
                                Slot(t.Item7)))),
                ListenTo(Reference(7))),
            (
                "Merge of eight streams",
                ListenTo(
                    firstStreamSink.Merge(
                            stream2: secondStreamSink,
                            s3: thirdStreamSink,
                            s4: fourthStreamSink,
                            s5: fifthStreamSink,
                            s6: sixthStreamSink,
                            s7: seventhStreamSink,
                            s8: eighthStreamSink)
                        .Map(static t =>
                            Show(
                                Slot(t.Item1),
                                Slot(t.Item2),
                                Slot(t.Item3),
                                Slot(t.Item4),
                                Slot(t.Item5),
                                Slot(t.Item6),
                                Slot(t.Item7),
                                Slot(t.Item8)))),
                ListenTo(Reference(8)))
        ];

        IReadOnlyList<Action<int>> sends =
        [
            firstStreamSink.Send,
            v => secondStreamSink.Send($"s{v}"),
            v => thirdStreamSink.Send((char)('a' + v % 26)),
            v => fourthStreamSink.Send(v * 1000L),
            v => fifthStreamSink.Send(v % 2 == 0),
            v => sixthStreamSink.Send((short)v),
            v => seventhStreamSink.Send((byte)(v % 256)),
            v => eighthStreamSink.Send((uint)v)
        ];

        Random random = new(9876);

        for (int i = 1; i <= 500; i++)
        {
            // Each input fires in this transaction if random.Next(2) gives 0, in a random sequence.
            // The values change with each transaction. Thus, a value that stays from an earlier
            // transaction gives a different string.
            int[] order = [.. Enumerable.Range(start: 0, count: sends.Count).OrderBy(_ => random.Next())];
            bool[] send = [.. order.Select(_ => random.Next(2) == 0)];
            int transaction = i;

            Transaction.RunVoid(() =>
            {
                for (int k = 0; k < order.Length; k++)
                {
                    if (send[k])
                    {
                        sends[order[k]](transaction * 10 + order[k]);
                    }
                }
            });
        }

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        foreach ((string name, List<string> actual, List<string> expected) in checks)
        {
            await Assert.That(expected.Count).IsGreaterThan(0).Because(name);

            await Assert.That(actual)
                .IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching)
                .Because(name);
        }

        return;

        Stream<string> Reference(int count) =>
            texts.Take(count)
                .Select((textStream, index) => textStream.Map(v => Slots(index: index, count: count, value: v)))
                .Merge(f: static (l, r) => [.. l.Zip(second: r, resultSelector: static (x, y) => x == "-" ? y : x)])
                .Map(static slots => Show(slots));

        static string[] Slots(int index, int count, string value) =>
        [
            .. Enumerable.Range(start: 0, count: count).Select(i => i == index ? value : "-")
        ];

        static string Slot<T>(Maybe<T> m) => m.Match(onSome: static v => $"{v}", onNone: static () => "-");

        static string Show(params string[] slots) => string.Join(separator: "|", value: slots);

        List<string> ListenTo(Stream<string> stream)
        {
            List<string> @out = [];
            listeners.Add(stream.Listen(@out.Add));
            return @out;
        }
    }

    [Test]
    public async Task TestSnapshotLatestValues()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        List<int> @out = [];

        IListener listener =
            Transaction.Run(() =>
                firstCellSink.Values()
                    .SnapshotLatest(cell: secondCellSink, f: static (a, b) => a + b)
                    .Listen(@out.Add));

        Transaction.RunVoid(() =>
        {
            firstCellSink.Send(2);
            secondCellSink.Send(20);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [11, 22], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestSnapshotLatestBehavior()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(0);
        List<int> @out = [];

        IListener listener =
            streamSink.SnapshotLatest(behavior: behaviorSink, f: static (a, v) => a + v).Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            streamSink.Send(1);
            behaviorSink.Send(100);
        });

        streamSink.Send(2);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [101, 102], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestSnapshotLatestLift()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        CellSink<int> thirdCellSink = Cell.CreateSink(100);
        List<int> @out = [];

        IListener listener =
            firstCellSink.Updates()
                .SnapshotLatest(secondCellSink.Lift(cell2: thirdCellSink, f: static (b, c) => b + c))
                .Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            firstCellSink.Send(2);
            secondCellSink.Send(20);
            thirdCellSink.Send(200);
        });

        Transaction.RunVoid(() =>
        {
            thirdCellSink.Send(300);
            firstCellSink.Send(3);
        });

        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [220, 320], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestListen()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        List<int> @out = [];

        ((Action)(() =>
        {
            IListener listener = streamSink.Listen(@out.Add);

            streamSink.Send(1);
            streamSink.Send(2);

            // The listener must live until the block returns. In a Release build, the JIT reads a
            // local as dead after its last use. Thus, a collection during the sends can remove the
            // listener before the block ends. This read is that last use. The collection after
            // the block removes the listener, as the test asks.
            GC.KeepAlive(listener);
        }))();

        Collect();
        streamSink.Send(3);
        streamSink.Send(4);

        await Assert.That(@out.Count).IsEqualTo(2);
    }

    [Test]
    public async Task TestListenWithMap()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        List<int> @out = [];

        ((Action)(() =>
        {
            Stream<int> secondStream = streamSink.Map(static v => v + 1);

            ((Action)(() =>
            {
                IListener listener = secondStream.Listen(@out.Add);

                streamSink.Send(1);
                streamSink.Send(2);

                // See TestListen.
                GC.KeepAlive(listener);
            }))();

            Collect();

            ((Action)(() =>
            {
                IListener listener = secondStream.Listen(@out.Add);

                streamSink.Send(3);
                streamSink.Send(4);
                streamSink.Send(5);

                // See TestListen.
                GC.KeepAlive(listener);
            }))();
        }))();

        Collect();
        streamSink.Send(6);
        streamSink.Send(7);

        await Assert.That(@out.Count).IsEqualTo(5);
    }

    [Test]
    public async Task TestUnlisten()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        List<int> @out = [];

        ((Action)(() =>
        {
            // ReSharper disable once UnusedVariable
            IListener listener = streamSink.Listen(@out.Add);

            streamSink.Send(1);

            listener.Dispose();

            streamSink.Send(2);
        }))();

        streamSink.Send(3);
        streamSink.Send(4);

        await Assert.That(@out.Count).IsEqualTo(1);
    }

    [Test]
    public async Task TestUnlistenWeak()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        List<int> @out = [];

        ((Action)(() =>
        {
            // ReSharper disable once UnusedVariable
            IListener listener = streamSink.Listen(@out.Add);

            streamSink.Send(1);

            listener.Dispose();

            streamSink.Send(2);
        }))();

        streamSink.Send(3);
        streamSink.Send(4);

        await Assert.That(@out.Count).IsEqualTo(1);
    }

    [Test]
    public async Task TestMultipleUnlisten()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        List<int> @out = [];

        ((Action)(() =>
        {
            // ReSharper disable once UnusedVariable
            IListener listener = streamSink.Listen(@out.Add);

            streamSink.Send(1);

            listener.Dispose();
            listener.Dispose();

            streamSink.Send(2);

            listener.Dispose();
        }))();

        streamSink.Send(3);
        streamSink.Send(4);

        await Assert.That(@out.Count).IsEqualTo(1);
    }

    [Test]
    public async Task TestMultipleUnlistenWeak()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        List<int> @out = [];

        ((Action)(() =>
        {
            // ReSharper disable once UnusedVariable
            IListener listener = streamSink.Listen(@out.Add);

            streamSink.Send(1);

            listener.Dispose();
            listener.Dispose();

            streamSink.Send(2);

            listener.Dispose();
        }))();

        streamSink.Send(3);
        streamSink.Send(4);

        await Assert.That(@out.Count).IsEqualTo(1);
    }

    [Test]
    public async Task TestListenOnce()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        List<char> @out = [];
        IListener listener = streamSink.ListenOnce(@out.Add);
        streamSink.Send('A');
        streamSink.Send('B');
        streamSink.Send('C');
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ['A'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestListenOnceUnlistenBeforeTheFirstFiring()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        List<char> @out = [];
        IListener listener = streamSink.ListenOnce(@out.Add);
        listener.Dispose();
        streamSink.Send('A');
        await Assert.That(@out).IsEmpty();
    }

    [Test]
    public async Task TestListenOnceAsync()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();

        new Thread(() =>
        {
            Thread.Sleep(250);
            streamSink.Send('A');
            streamSink.Send('B');
            streamSink.Send('C');
        }).Start();

        char r = await streamSink.ListenOnceAsync();
        await Assert.That(r).IsEqualTo('A');
    }

    [Test]
    public async Task TestListenOnceAsyncWithCleanup()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();

        new Thread(() =>
        {
            Thread.Sleep(250);
            streamSink.Send('A');
            streamSink.Send('B');
            streamSink.Send('C');
        }).Start();

        Task<char> t = streamSink.ListenOnceAsync();
        Collect();
        char r = await t;
        await Assert.That(r).IsEqualTo('A');
    }

    [Test]
    public async Task TestListenOnceAsyncSameThread()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        Task<char> t = streamSink.ListenOnceAsync();
        streamSink.Send('A');
        streamSink.Send('B');
        streamSink.Send('C');
        char r = await t;
        await Assert.That(r).IsEqualTo('A');
    }

    [Test]
    public async Task TestListenOnceAsyncSameThreadWithCleanup()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        Task<char> t = streamSink.ListenOnceAsync();
        Collect();
        streamSink.Send('A');
        streamSink.Send('B');
        streamSink.Send('C');
        char r = await t;
        await Assert.That(r).IsEqualTo('A');
    }

    [Test]
    public async Task TestListenOnceAsyncCancelledBeforeTheFirstFiring()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        using CancellationTokenSource cts = new();
        Task<char> t = streamSink.ListenOnceAsync(cts.Token);

        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8,
        // and this compiles for net472 as well.
        cts.Cancel();
        streamSink.Send('A');
        await Assert.That(t.IsCanceled).IsTrue();
    }

    // A caller tells its own cancellation from a different one by the token of the exception. Thus,
    // the exception of a canceled task must carry the token of the caller.
    [Test]
    public async Task ListenOnceAsync_CanceledWhileItWaits_ThrowsWithTheTokenOfTheCaller()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        using CancellationTokenSource cts = new();
        Task<int> task = streamSink.ListenOnceAsync(cts.Token);

        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this compiles for net472.
        cts.Cancel();

        OperationCanceledException? exception = await Assert.That(() => task).Throws<OperationCanceledException>();
        await Assert.That(exception?.CancellationToken).IsEqualTo(cts.Token);
    }

    [Test]
    public async Task ListenOnceAsync_CanceledBeforeTheCall_ThrowsWithTheTokenOfTheCaller()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        using CancellationTokenSource cts = new();

        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this compiles for net472.
        cts.Cancel();
        Task<int> task = streamSink.ListenOnceAsync(cts.Token);

        OperationCanceledException? exception = await Assert.That(() => task).Throws<OperationCanceledException>();
        await Assert.That(exception?.CancellationToken).IsEqualTo(cts.Token);
    }

    // A11: a transaction that fails did not occur. Thus, Once, ListenOnce, and ListenOnceAsync wait
    // for the next firing that commits. Before, the task failed with the exception of an unrelated
    // listener, and ListenOnce was used up or not by the sequence of the two listeners.
    //
    // The first listener comes to the stream before the three, and the last one after them.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task OnceAndListenOnceAndListenOnceAsync_AfterATransactionThatFails_TakeTheNextFiring(bool firstThrows)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> onceValues = [];
        List<int> listenOnceValues = [];

        using IListener firstListener = streamSink.Listen(x => ThrowAtOne(x: x, throws: firstThrows));
        using IListener onceListener = streamSink.Once().Listen(onceValues.Add);
        using IListener listenOnceListener = streamSink.ListenOnce(listenOnceValues.Add);
        Task<int> task = streamSink.ListenOnceAsync();

        // The two maps put this listener after the three.
        using IListener lastListener =
            streamSink.Map(static x => x).Map(static x => x).Listen(x => ThrowAtOne(x: x, throws: !firstThrows));

        await Assert.That(() => streamSink.Send(1)).ThrowsExactly<InvalidOperationException>();

        await Assert.That(task.IsCompleted).IsFalse();

        streamSink.Send(2);
        streamSink.Send(3);

        // Without this line here and below, a wait that did not take the firing makes the test hang.
        await Assert.That(task.IsCompleted).IsTrue();
        await Assert.That(await task).IsEqualTo(2);

        // A handler of Listen runs in the transaction. Thus, it can get the value of a transaction that
        // then fails, and it gets the value of the next one also.
        int[] expected = firstThrows ? [2] : [1, 2];

        await Assert.That(onceValues).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
        await Assert.That(listenOnceValues).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);

        return;

        static void ThrowAtOne(int x, bool throws)
        {
            if (throws && x == 1)
            {
                throw new InvalidOperationException("The test fails this transaction.");
            }
        }
    }

    // The handler itself fails the transaction. The next firing goes to it again.
    [Test]
    public async Task ListenOnce_WhenItsHandlerThrows_GivesTheNextFiringToTheHandler()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        using IListener listener =
            streamSink.ListenOnce(x =>
            {
                @out.Add(x);

                if (x == 1)
                {
                    throw new InvalidOperationException("The handler throws.");
                }
            });

        await Assert.That(() => streamSink.Send(1)).ThrowsExactly<InvalidOperationException>();

        streamSink.Send(2);
        streamSink.Send(3);

        await Assert.That(@out).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    // The sample phase of a transaction makes the first value of a cell that the transaction
    // builds, and that phase comes after each listener. A throw there fails the transaction after
    // the listener of the task ran.
    [Test]
    public async Task ListenOnceAsync_WhenTheFirstValueOfANewCellThrows_WaitsForTheNextFiring()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> cellSink = Cell.CreateSink(0);
        InvalidOperationException fromCell = new("The first value of the cell throws.");
        Task<int> task = streamSink.ListenOnceAsync();

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    streamSink.Send(1);
                    _ = cellSink.Map<int, int>(_ => throw fromCell);
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(task.IsCompleted).IsFalse();

        streamSink.Send(2);

        await Assert.That(task.IsCompleted).IsTrue();
        await Assert.That(await task).IsEqualTo(2);
    }

    // The value arrives when the transaction commits. A listener that runs after the listener of
    // the task, in the same transaction, must find a task that is not complete.
    [Test]
    public async Task ListenOnceAsync_CompletesItsTaskWhenTheTransactionCommitsAndNotBefore()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Task<int> task = streamSink.ListenOnceAsync();
        bool completedInTheTransaction = true;

        using IListener afterListener =
            streamSink.Map(static x => x)
                .Map(static x => x)
                .Listen(_ => completedInTheTransaction = task.IsCompleted);

        streamSink.Send(1);

        await Assert.That(completedInTheTransaction).IsFalse();
        await Assert.That(await task).IsEqualTo(1);
    }

    // The stream fired, and the transaction failed before the listener of the task ran. An operator
    // below the stream threw, and each operator comes before the listeners. The value is not from
    // a transaction that committed, thus the task waits for the next firing.
    [Test]
    public async Task ListenOnceAsync_WhenAnOperatorThrowsAfterTheStreamFired_WaitsForTheNextFiring()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        InvalidOperationException fromOperator = new("An operator throws.");
        Task<int> task = streamSink.ListenOnceAsync();

        using IListener otherListener = streamSink.Map(x => x == 1 ? throw fromOperator : x).Listen(static _ => { });

        await Assert.That(() => streamSink.Send(1)).ThrowsExactly<InvalidOperationException>();

        await Assert.That(task.IsCompleted).IsFalse();

        streamSink.Send(2);

        await Assert.That(task.IsCompleted).IsTrue();
        await Assert.That(await task).IsEqualTo(2);
    }

    // The listener comes to the stream in a transaction in which the stream fired before. The
    // transaction sends that firing to the new listener at its end, and here it fails before that.
    [Test]
    public async Task ListenOnceAsync_WhenItComesAfterTheFiringInATransactionThatFails_WaitsForTheNextFiring()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        InvalidOperationException fromOperator = new("An operator throws.");
        Task<int>? task = null;

        using IListener otherListener =
            streamSink.Map(x =>
                {
                    task ??= streamSink.ListenOnceAsync();

                    return x;
                })
                .Map(x => x == 1 ? throw fromOperator : x)
                .Listen(static _ => { });

        await Assert.That(() => streamSink.Send(1)).ThrowsExactly<InvalidOperationException>();

        Task<int> started = task ?? throw new InvalidOperationException("The map did not run.");

        await Assert.That(started.IsCompleted).IsFalse();

        streamSink.Send(2);

        await Assert.That(started.IsCompleted).IsTrue();
        await Assert.That(await started).IsEqualTo(2);
    }

    // The same listener in a transaction that commits gets the firing that came before it.
    [Test]
    public async Task ListenOnceAsync_WhenItComesAfterTheFiringInATransactionThatCommits_GivesThatValue()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Task<int>? task = null;

        using IListener otherListener =
            streamSink.Map(x =>
                {
                    task ??= streamSink.ListenOnceAsync();

                    return x;
                })
                .Listen(static _ => { });

        streamSink.Send(1);

        Task<int> started = task ?? throw new InvalidOperationException("The map did not run.");

        await Assert.That(await started).IsEqualTo(1);
    }

    // A transaction that fails before the stream fires gives the stream no firing, thus the task
    // waits. The body of a transaction comes before each firing, and so does an operator above the
    // stream. The next firing completes the task.
    [Test]
    public async Task ListenOnceAsync_WhenTheTransactionFailsBeforeTheStreamFires_WaitsForTheNextFiring()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        bool operatorThrows = false;

        // ReSharper disable once AccessToModifiedClosure - The map must read the flag at each firing, and the test
        // changes it between two sends.
        Stream<int> stream =
            sourceStreamSink.Map(x => operatorThrows ? throw new InvalidOperationException("An operator throws.") : x);

        Task<int> task = stream.ListenOnceAsync();

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    sourceStreamSink.Send(1);

                    throw new InvalidOperationException("The body of the transaction throws.");
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(task.IsCompleted).IsFalse().Because("the body threw before the stream fired");

        operatorThrows = true;

        await Assert.That(() => sourceStreamSink.Send(2)).ThrowsExactly<InvalidOperationException>();

        await Assert.That(task.IsCompleted).IsFalse().Because("the operator above the stream threw");

        operatorThrows = false;
        sourceStreamSink.Send(3);

        await Assert.That(await task).IsEqualTo(3);
    }

    // A posted action runs in a transaction of its own. The firing here is in a posted action
    // whose transaction fails, thus the task waits for the next firing.
    [Test]
    public async Task ListenOnceAsync_WhenTheFiringIsInAPostedActionWhoseTransactionFails_WaitsForTheNextFiring()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        InvalidOperationException fromListener = new("The test fails this transaction.");
        Task<int> task = streamSink.ListenOnceAsync();

        using IListener throwerListener =
            streamSink.Map(static x => x)
                .Map(static x => x)
                // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local - The throw is the test.
                .Listen(x =>
                {
                    if (x == 1)
                    {
                        throw fromListener;
                    }
                });

        await Assert.That(() => Transaction.RunVoid(() => Transaction.Post(() => streamSink.Send(1))))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(task.IsCompleted).IsFalse();

        streamSink.Send(2);

        await Assert.That(task.IsCompleted).IsTrue();
        await Assert.That(await task).IsEqualTo(2);
    }

    // A posted action that throws does not fail the transaction that posted it, which committed
    // before the posted action ran. Thus, the transaction committed the value of the stream, and
    // the task gives it.
    [Test]
    public async Task ListenOnceAsync_WhenAPostedActionThrowsAfterTheCommit_GivesTheValue()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Task<int> task = streamSink.ListenOnceAsync();

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    streamSink.Send(1);
                    Transaction.Post(static () => throw new InvalidOperationException("The posted action throws."));
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(await task).IsEqualTo(1);
    }

    // A cancellation that arrives in the transaction of the firing, after the listener of the task
    // ran, comes before the commit. Thus, the task ends as canceled.
    [Test]
    public async Task ListenOnceAsync_CanceledInTheTransactionOfTheFiring_IsCanceled()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        using CancellationTokenSource cts = new();
        Task<int> task = streamSink.ListenOnceAsync(cts.Token);

        // ReSharper disable once AccessToDisposedClosure - The listener runs in the send below, before the disposal.
        // ReSharper disable once MethodHasAsyncOverload - CancelAsync arrived in .NET 8, and this compiles for net472.
        using IListener afterListener = streamSink.Map(static x => x).Map(static x => x).Listen(_ => cts.Cancel());

        streamSink.Send(1);

        await Assert.That(task.IsCanceled).IsTrue();
    }

    // The listener sends each decrement on a different thread. The test waits for each send before
    // the next step, thus the counter goes up and down in a known sequence, with no delay.
    [Test]
    public async Task TestListenAsync()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        Cell<int> firstCell = cellSink.Map(static x => x + 1);
        Cell<int> secondCell = cellSink.Map(static x => x * 2);
        List<int> results = [];
        List<Task> decrements = [];

        (Cell<int> calledCell, IListener listener) =
            Transaction.Run(() =>
            {
                Cell<int> resultCell = firstCell.Lift(cell2: secondCell, f: static (x, y) => x + y);
                Stream<Unit> incrementStream = resultCell.Values().MapTo(Unit.Value);
                StreamSink<Unit> decrementStreamSink = Stream.CreateSink<Unit>();

                Cell<int> calledLocalCell =
                    Cell.Loop<int>()
                        .WithoutCaptures(calledLoop =>
                            incrementStream.MapTo(1)
                                .Merge(stream2: decrementStreamSink.MapTo(-1), f: static (x, y) => x + y)
                                .Snapshot(cell: calledLoop, f: static (u, c) => c + u)
                                .Hold(0));

                IListener lLocalListener =
                    resultCell.Listen(v =>
                    {
                        results.Add(v);
                        decrements.Add(Task.Run(() => decrementStreamSink.Send(Unit.Value)));
                    });

                return (calledLocalCell, lLocalListener);
            });

        await Task.WhenAll(decrements);

        List<int> calledResults = [];
        IListener secondListener = calledCell.Listen(calledResults.Add);

        cellSink.Send(2);
        await Task.WhenAll(decrements);
        cellSink.Send(3);
        await Task.WhenAll(decrements);

        secondListener.Dispose();
        listener.Dispose();

        await Assert.That(results).IsEquivalentTo(expected: [4, 7, 10], ordering: CollectionOrdering.Matching);

        await Assert.That(calledResults)
            .IsEquivalentTo(expected: [0, 1, 0, 1, 0], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestStreamLoop()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        Stream<int> stream =
            Stream.Loop<int>()
                .WithoutCaptures(sl =>
                {
                    Cell<int> cell = sl.Map(static v => v + 2).Hold(0);
                    return streamSink.Snapshot(cell: cell, f: static (x, y) => x + y);
                });

        List<int> @out = [];
        IListener listener = stream.Listen(@out.Add);
        streamSink.Send(3);
        streamSink.Send(4);
        streamSink.Send(7);
        streamSink.Send(8);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [3, 9, 18, 28], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestStreamLoopDefer()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        Stream<int> stream =
            Stream.Loop<int>()
                .WithoutCaptures(streamLoop =>
                    Operational.Defer(streamSink.OrElse(streamLoop).Filter(static v => v < 5).Map(static v => v + 1)));

        List<int> @out = [];
        IListener listener = stream.Listen(@out.Add);
        streamSink.Send(2);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [3, 4, 5], ordering: CollectionOrdering.Matching);
    }

    // Node ranks index directly into the prioritized queue's backing array, which starts at
    // 1000 entries. A chain this long pushes ranks over that boundary and over some
    // regrowth operations. That queue is static. Thus, an error here did not only fail the deep
    // graph. It left the queue unusable for each subsequent transaction in the process, which is
    // what the trailing shallow chain checks.
    [Test]
    public async Task TestDeepChainGrowsPrioritizedQueue()
    {
        foreach (int depth in new[] { 999, 1000, 1001, 2000, 5000 })
        {
            StreamSink<int> streamSink = Stream.CreateSink<int>();
            Stream<int> stream = streamSink;

            for (int i = 0; i < depth; i++)
            {
                stream = stream.Map(static v => v + 1);
            }

            List<int> @out = [];
            IListener listener = stream.Listen(@out.Add);
            streamSink.Send(0);
            listener.Dispose();

            await Assert.That(@out)
                .IsEquivalentTo(expected: [depth], ordering: CollectionOrdering.Matching)
                .Because($"chain of depth {depth}");
        }

        StreamSink<int> shallowStreamSink = Stream.CreateSink<int>();
        List<int> shallowOut = [];
        IListener shallowListener = shallowStreamSink.Map(static v => v + 1).Listen(shallowOut.Add);
        shallowStreamSink.Send(1);
        shallowListener.Dispose();

        await Assert.That(shallowOut).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
    }

    private static void Collect()
    {
        // Each generation, not only generation 0. These tests are correct only if a GC reclaims a
        // listener when no code roots it. A generation-0 collection reclaims only what stays in
        // generation 0. A full suite in one process allocates a sufficient quantity, thus the GC
        // usually moves the listener to a higher generation before the test asks. An object in a
        // higher generation survives the collection and continues to fire. That is how TestListen
        // was correct locally and on the branch build, and was incorrect on the PR build of the same
        // commit. It reported four sends where it wanted two.
        //
        // The finalizer step and the second collection are for the sweep mechanism of
        // StreamListenerManager, which asks for a sweep when a GC finalizes it. No code here waits on
        // that sweep, because Send removes the dead targets itself. A run of it keeps this test from
        // a collection that it leaves for whatever runs next.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
