using System;
using System.Collections.Generic;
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

    private sealed class OnlyForTheNullNodeTest;
}
