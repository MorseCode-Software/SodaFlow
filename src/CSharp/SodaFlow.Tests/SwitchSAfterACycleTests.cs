using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers a stream switch that selects a stream below itself while it has no
///     listener (B120). The first listen finds the cycle. Before, a second listen
///     gave a listener that got nothing, also after the selection was correct.
/// </summary>
public sealed class SwitchSAfterACycleTests
{
    // The first listen throws, and the selection keeps a link to the stream below. Before, the
    // second listen was not the first link of that stream, thus it did not link the stream again.
    [Test]
    public async Task EachListenAfterACyclicSelectionThrows()
    {
        CycleGraph graph = new();

        graph.SelectorCellSink.Send(graph.DownStream);

        await Assert.That(() => graph.DownStream.Listen(static _ => { })).ThrowsExactly<DependencyCycleException>();
        await Assert.That(() => graph.DownStream.Listen(static _ => { })).ThrowsExactly<DependencyCycleException>();
    }

    // After the program selects the source again, a new listener on the stream below gets each
    // value. Before, the second listen gave a listener, and with it the stream stayed dead until
    // each listener on it went away.
    [Test]
    public async Task AListenAfterTheSelectionIsCorrectGetsTheValues()
    {
        CycleGraph graph = new();
        List<int> seen = [];

        graph.SelectorCellSink.Send(graph.DownStream);

        await Assert.That(() => graph.DownStream.Listen(static _ => { })).ThrowsExactly<DependencyCycleException>();

        using IListener? secondListener = ListenOrNull(graph.DownStream);

        graph.SelectorCellSink.Send(graph.SourceStreamSink);
        graph.SourceStreamSink.Send(10);

        using IListener listener = graph.DownStream.Listen(seen.Add);

        graph.SourceStreamSink.Send(20);
        graph.SourceStreamSink.Send(30);

        await Assert.That(seen).IsEquivalentTo([21, 31]);
    }

    // While the stream below links again, the switch reads its selector, and the function of the
    // selector holds that same stream. The hold is a new link to the stream while its link runs.
    // That link must not start the link of the stream again, and the hold is legal.
    [Test]
    public async Task AHoldOfTheStreamInTheFunctionOfTheSelectorWorks()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        CellSink<int> keyCellSink = Cell.CreateSink(0);

        // The function of the selector gets the stream below after the map makes it.
        Stream<int>?[] downStreams = [null];
        Cell<int>? heldCell = null;

        Cell<Stream<int>> selectorCell = keyCellSink.Map(Stream<int> (_) =>
        {
            if (downStreams[0] is { } belowStream && heldCell == null)
            {
                heldCell = belowStream.Hold(0);
            }

            return sourceStreamSink;
        });

        Stream<int> downStream = selectorCell.SwitchS().Map(static v => v + 5);
        downStreams[0] = downStream;

        // A firing with no listener unlinks the chain. The new key then makes the value of the
        // selector stale, thus the link of the switch runs its function.
        sourceStreamSink.Send(0);
        keyCellSink.Send(1);

        List<int> seen = [];
        using IListener listener = downStream.Listen(seen.Add);

        sourceStreamSink.Send(10);

        await Assert.That(seen).IsEquivalentTo([15]);
        await Assert.That(heldCell?.Sample()).IsEqualTo(15);
    }

    // A listen that a program makes after it caught the exception of the cycle. Gives null when
    // the listen throws it again.
    private static IListener? ListenOrNull(Stream<int> stream)
    {
        try
        {
            return stream.Listen(static _ => { });
        }
        catch (DependencyCycleException)
        {
            return null;
        }
    }

    // A switch of streams, and a map below it. Nothing listens, and a firing of the source unlinks
    // each node before the selector selects the map.
    private sealed class CycleGraph
    {
        internal CycleGraph()
        {
            this.SourceStreamSink = Stream.CreateSink<int>();
            this.SelectorCellSink = Cell.CreateSink<Stream<int>>(this.SourceStreamSink);
            this.DownStream = this.SelectorCellSink.SwitchS().Map(static v => v + 1);
            this.SourceStreamSink.Send(0);
        }

        internal StreamSink<int> SourceStreamSink { get; }

        internal CellSink<Stream<int>> SelectorCellSink { get; }

        internal Stream<int> DownStream { get; }
    }
}
