using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     A mutable listener owns the listener it points at. Thus, the listener it
///     replaces stops.
/// </summary>
public sealed class MutableListenerTests
{
    [Test]
    public async Task SetListenerStopsTheListenerItReplaces()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<string> seen = [];
        MutableListener listener = new();

        listener.SetListener(streamSink.ListenImpl(v => seen.Add("first:" + v)));
        listener.SetListener(streamSink.ListenImpl(v => seen.Add("second:" + v)));
        streamSink.Send(1);
        listener.Dispose();

        await Assert.That(seen).IsEquivalentTo(expected: ["second:1"], ordering: CollectionOrdering.Matching);
    }

    // A set of the listener that is already the target must not stop it. Otherwise, a caller that
    // sets the same listener again by mistake loses it with no message.
    [Test]
    public async Task SetListenerWithTheSameListenerKeepsIt()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        MutableListener firstListener = new();
        IListenerInternal secondListener = streamSink.ListenImpl(seen.Add);

        firstListener.SetListener(secondListener);
        firstListener.SetListener(secondListener);
        streamSink.Send(1);
        firstListener.Dispose();

        await Assert.That(seen).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }
}
