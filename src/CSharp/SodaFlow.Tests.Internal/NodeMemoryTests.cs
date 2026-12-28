using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Tests memory that a node or a derived behavior keeps after it has no use.
/// </summary>
public sealed class NodeMemoryTests
{
    // The entry of each listener firing is on the shared null node of its type. That node never
    // changes rank, thus its entries go into no list. Before, the list grew to the largest
    // transaction and kept its size for the life of the process (O61). The type is of this test
    // only, thus no other test uses the same null node.
    [Test]
    public async Task TheSharedNullNodeKeepsNoListOfEntries()
    {
        StreamSink<OnlyForTheNullNodeTest> streamSink = Stream.CreateSink<OnlyForTheNullNodeTest>(
            coalesce: static (_, right) => right);

        List<IListener> listeners = [];

        for (int i = 0; i < 100; i++)
        {
            listeners.Add(streamSink.Listen(static _ => { }));
        }

        streamSink.Send(new OnlyForTheNullNodeTest());

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(Node<OnlyForTheNullNodeTest>.Null.Entries?.Capacity ?? 0).IsEqualTo(0);
    }

    // The registry reads the weak reference of the first attached listener of a stream, which must
    // be the target of a link. Before, a different first listener made the node keep a weak handle
    // to the stream, in a field that each stream node paid for (O71).
    [Test]
    public async Task AFirstAttachedListenerThatIsNotATargetThrows()
    {
        Stream<int> stream = TransactionInternal.Apply(code: static (_, _) => new Stream<int>());

        await Assert.That(() => TransactionInternal.Apply(code: (_, _) =>
            {
                stream.Node.Attach(new NotATarget());

                return 0;
            }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("The first listener that a stream attaches must be the target of a link.");
    }

    // A map with no listener unlinks at the first firing of its input, and its behavior keeps the
    // value of the unlink for the first read. A read of a newer value then lets that value go.
    // Before, the behavior kept it for the life of the cell, beside the current value (O79).
    [Test]
    public async Task AMapWithNoListenerLetsTheValueOfItsUnlinkGo()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        WeakReference?[] made = new WeakReference?[4];

        Cell<Payload> mappedCell = cellSink.Map(v =>
        {
            Payload payload = new(v);
            made[v] = new WeakReference(payload);

            return payload;
        });

        cellSink.Send(1);
        await Assert.That(ReadTheValue(mappedCell)).IsEqualTo(1);
        cellSink.Send(2);
        await Assert.That(ReadTheValue(mappedCell)).IsEqualTo(2);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        await Assert.That(made[1]?.IsAlive ?? true).IsFalse();
        await Assert.That(made[2]?.IsAlive ?? false).IsTrue();

        GC.KeepAlive(mappedCell);
    }

    // Not inlined, thus no local of the test holds the value that the read gives.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ReadTheValue(Behavior<Payload> behavior) => behavior.SampleImpl().Value;

    private sealed class OnlyForTheNullNodeTest;

    private sealed class Payload(int value)
    {
        public int Value { get; } = value;
    }

    private sealed class NotATarget : IListenerWithWeakReference
    {
        public void Unlisten()
        {
        }
    }
}
