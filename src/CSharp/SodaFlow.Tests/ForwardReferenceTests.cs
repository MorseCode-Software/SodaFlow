using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class ForwardReferenceTests
{
    [Test]
    public async Task TestWithoutCapturesResolvesTheReference()
    {
        Node node =
            ForwardReference<Node>.WithoutCaptures(static reference => Node.WithChildHolding(reference.AsCell()));

        await Assert.That(node.Child.Parent.Sample()).IsSameReferenceAs(node);
    }

    [Test]
    public async Task TestWithoutCapturesReturnsWhatTheFunctionProduced()
    {
        object? produced = null;

        object result =
            ForwardReference<object>.WithoutCaptures(_ =>
            {
                produced = new object();
                return produced;
            });

        await Assert.That(result).IsSameReferenceAs(produced);
    }

    [Test]
    public async Task TestWithoutCapturesRunsTheFunctionOnce()
    {
        int calls = 0;

        // ReSharper disable once ReturnValueOfPureMethodIsNotUsed - Testing for side effect only.
        ForwardReference<int>.WithoutCaptures(_ =>
        {
            calls++;
            return 1;
        });

        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task TestWithoutCapturesReferenceNeverChanges()
    {
        // The cell loop with one value. The reference resolves one time and stays.
        Node node =
            ForwardReference<Node>.WithoutCaptures(static reference => Node.WithChildHolding(reference.AsCell()));

        List<Node> @out = [];

        using (node.Child.Parent.Listen(@out.Add))
        {
        }

        await Assert.That(@out).IsEquivalentTo(expected: [node], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestWithCapturesResolvesTheReferenceAndReturnsTheCaptures()
    {
        (Node node, StreamSink<int> streamSink) =
            ForwardReference<Node>.WithCaptures(static reference =>
                (Value: Node.WithChildHolding(reference.AsCell()), Captures: Stream.CreateSink<int>()));

        await Assert.That(node.Child.Parent.Sample()).IsSameReferenceAs(node);
        await Assert.That(streamSink).IsNotNull();
    }

    [Test]
    public async Task TestWithCapturesRunsTheFunctionOnce()
    {
        int calls = 0;

        // ReSharper disable once ReturnValueOfPureMethodIsNotUsed - Testing for side effect only.
        ForwardReference<int>.WithCaptures(_ =>
        {
            calls++;
            return (Value: 1, Captures: 2);
        });

        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task TestTwoObjectsCanReferToEachOther()
    {
        // At the construction of each one, the other one is not available. This is the cycle that
        // this code breaks.
        (Node node, Child child) =
            ForwardReference<Node>.WithCaptures(static reference =>
            {
                Child c = new(reference.AsCell());
                return (Value: Node.WithChildHolding(reference.AsCell()), Captures: c);
            });

        await Assert.That(child.Parent.Sample()).IsSameReferenceAs(node);
        await Assert.That(node.Child.Parent.Sample()).IsSameReferenceAs(node);
    }

    [Test]
    public async Task TestWorksInsideAnExistingTransaction()
    {
        Node node =
            Transaction.Run(static () =>
                ForwardReference<Node>.WithoutCaptures(static reference => Node.WithChildHolding(reference.AsCell())));

        await Assert.That(node.Child.Parent.Sample()).IsSameReferenceAs(node);
    }

    [Test]
    public async Task TestAWaitOnAnObjectThatSwitchesOntoItsOwnOutput()
    {
        // The object switches onto a stream that comes from its own output, and a second switch
        // has an outer that depends on that loop. The keep-alive set of each switch can then
        // reach itself. A listener that a root holds went around that loop until the stack
        // overflowed. ListenOnceAsync makes the one listener that a root holds.
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        Looped looped =
            Transaction.Run(() =>
                ForwardReference<Looped>.WithoutCaptures(reference =>
                {
                    Stream<int> fromLoopStream = reference.Map(static l => l.Output).SwitchS();

                    Cell<int> totalCell =
                        fromLoopStream.OrElse(streamSink).Accum(initialState: 0, f: static (x, sum) => sum + x);

                    Stream<int> outputStream = totalCell.Map(Stream<int> (_) => streamSink).SwitchS();
                    return new Looped(outputStream: outputStream.Filter(static x => x < 0), totalCell: totalCell);
                }));

        Task<int> first = looped.Total.Updates().ListenOnceAsync();
        streamSink.Send(1);
        Task<int> second = looped.Total.Updates().ListenOnceAsync();
        streamSink.Send(2);

        await Assert.That(await first).IsEqualTo(1);
        await Assert.That(await second).IsEqualTo(3);
    }

    [Test]
    public async Task TestReferenceCannotBeReadDuringConstruction() =>
        // The reference is a promise about the value, and not the value. A read of it before the
        // construction function returns has no answer.
#pragma warning disable SF1001 // The read before the close is the subject of this test.
        await Assert.That(static () =>
                // ReSharper disable once ReturnValueOfPureMethodIsNotUsed - Testing for side effect only.
                ForwardReference<int>.WithoutCaptures(static reference => reference.Sample()))
            .ThrowsExactly<InvalidOperationException>();
#pragma warning restore SF1001 // The read before the close is the subject of this test.

    private sealed class Looped(Stream<int> outputStream, Cell<int> totalCell)
    {
        public Stream<int> Output { get; } = outputStream;

        public Cell<int> Total { get; } = totalCell;
    }

    private sealed class Child(Cell<Node> parentCell)
    {
        public Cell<Node> Parent { get; } = parentCell;
    }

    private sealed class Node(Child child)
    {
        public Child Child { get; } = child;

        public static Node WithChildHolding(Cell<Node> referenceCell) => new(new Child(referenceCell));
    }
}
