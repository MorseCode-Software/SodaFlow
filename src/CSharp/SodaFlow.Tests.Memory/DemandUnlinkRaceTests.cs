using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Memory;

/// <summary>
///     Tests the unlink of a merge in the last phase of a send while a different
///     thread releases the same node. The sweep releases a node in this way after
///     the garbage collector removes its stream.
/// </summary>
/// <remarks>
///     <para>
///         A merge that nothing observes keeps the links to its inputs until it
///         unlinks or the sweep releases it. An input that fires queues the unlink of
///         the merge, and the unlink runs in the last phase on the thread of the send.
///         The sweep runs on the cleanup thread.
///     </para>
///     <para>
///         This test holds the merges and calls Release itself. Thus, no collection
///         and no cleanup thread are necessary. The test can put each release next
///         to the unlink of the same node. It waits for the unlink of the node before
///         it, which IsUnlinked shows. No code can stop a thread between the two reads
///         of the unlink. Thus, the test does many rounds, until its time limit. One
///         round makes the merges, sends one time, and releases each merge.
///     </para>
/// </remarks>
public sealed class DemandUnlinkRaceTests
{
    private const int MergesPerRound = 500;

    // The time limit of the test. In this time, the test does many rounds, and the race can occur in
    // each round.
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(2);

    [Test]
    public async Task ASendThatUnlinksMergesDoesNotThrowWhileADifferentThreadReleasesThem()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        Stopwatch stopwatch = Stopwatch.StartNew();
        Exception? failure = null;
        int rounds = 0;

        while (failure == null && stopwatch.Elapsed < Duration)
        {
            DemandStreamNode<int>[] nodes = BuildMerges(firstStream: firstStreamSink, secondStream: secondStreamSink);

            // The release of a node starts while the send unlinks a node before it. The distance
            // changes from round to round, thus some release meets the unlink of its node.
            int lead = 1 + rounds % 3;

            SendState send = new();

            Thread releaser = new(() => ReleaseBehindTheUnlinks(nodes: nodes, lead: lead, send: send));

            releaser.Start();

            try
            {
                firstStreamSink.Send(1);
            }
            catch (Exception e)
            {
                failure = e;
            }
            finally
            {
                send.Ended = true;
            }

            releaser.Join();
            rounds++;
        }

        await Assert.That(failure)
            .IsNull()
            .Because($"the send of round {rounds} threw {failure}");
    }

    private static DemandStreamNode<int>[] BuildMerges(Stream<int> firstStream, Stream<int> secondStream)
    {
        DemandStreamNode<int>[] nodes = new DemandStreamNode<int>[MergesPerRound];

        for (int i = 0; i < MergesPerRound; i++)
        {
            nodes[i] = (DemandStreamNode<int>)firstStream.Merge(stream2: secondStream, f: static (x, y) => x + y).Node;
        }

        return nodes;
    }

    // The end of the send of one round, which the thread of the releases reads.
    private sealed class SendState
    {
        private volatile bool ended;

        public bool Ended
        {
            get => this.ended;
            set => this.ended = value;
        }
    }

    // Releases each node when the send starts to unlink the node `lead` places before it. A node
    // with no node at that distance goes when the first unlink starts. After the end of the send,
    // no unlink comes, thus the wait stops.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which the one caller gives.
    private static void ReleaseBehindTheUnlinks(DemandStreamNode<int>[] nodes, int lead, SendState send)
    {
        for (int i = 0; i < nodes.Length; i++)
        {
            DemandStreamNode<int> watched = nodes[Math.Max(val1: 0, val2: i - lead)];

            while (!watched.IsUnlinked && !send.Ended)
            {
                Thread.SpinWait(10);
            }

            ((StreamListenerManager.IEntry)nodes[i]).Release();
        }
    }
}
