using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Memory;

/// <summary>
///     Lifetime tests that run with plain <c>dotnet test</c>.
/// </summary>
/// <remarks>
///     <para>
///         These tests assert the lifetime of streams, listeners, and nodes with
///         weak references and the listener set of each node. Thus, they need no
///         profiler, and they examine the cleanup on each build.
///     </para>
///     <para>
///         Two things are deliberately not asserted. First, that a node stays
///         connected immediately after a collection:
///         <see cref="StreamListenerManager" /> unhooks nodes from a background
///         thread, thus that is a race. Second, which of the two cleanup paths did
///         the work. That is the background thread, or the lazy prune in
///         <c>Stream.Send</c> when a weak reference of the target died. What
///         matters is that the node becomes disconnected, thus these tests send a
///         value to force a deterministic outcome and check that.
///     </para>
/// </remarks>
public sealed class GarbageCollectionTests
{
    // The count of resets in the test of the folds from a lazy sample.
    private const int FoldResets = 100;

    // The one value that completes the wait of the last test.
    private const int LastValue = 99;

    [Test]
    public async Task MappedStreamIsCollectedOnceDroppedAndUnlistened()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<string> @out = [];

        WeakReference mapped = CreateMappedStreamAndUnlisten(streamSink: streamSink, @out: @out);

        await Assert.That(@out)
            .IsEquivalentTo(expected: ["3"], ordering: CollectionOrdering.Matching)
            .Because("the mapped stream should have fired while it was listening");

        Collect();

        await Assert.That(mapped.IsAlive)
            .IsFalse()
            .Because("nothing should still root a mapped stream after the caller drops it and unlistens");
    }

    [Test]
    public async Task SourceNodeIsDisconnectedAfterDownstreamIsCollected()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<string> @out = [];

        await Assert.That(streamSink.Node.GetListenersCopy().Count)
            .IsEqualTo(0)
            .Because("a fresh sink has no listeners");

        WeakReference mapped = CreateMappedStreamAndUnlisten(streamSink: streamSink, @out: @out);

        Collect();

        await Assert.That(mapped.IsAlive).IsFalse().Because("the mapped stream should have been collected");

        // Sending is what makes this deterministic. The cleanup thread unhooked
        // the node, or this send removes the target whose weak reference died.
        streamSink.Send(2);

        await Assert.That(streamSink.Node.GetListenersCopy().Count)
            .IsEqualTo(0)
            .Because("the source node should no longer be linked to a collected downstream stream");
    }

    [Test]
    public async Task EveryStreamInAChainIsCollected()
    {
        const int depth = 10;

        StreamSink<int> streamSink = Stream.CreateSink<int>();
        WeakReference[] chain = CreateChainAndUnlisten(stream: streamSink, depth: depth);

        Collect();

        for (int i = 0; i < chain.Length; i++)
        {
            await Assert.That(chain[i].IsAlive).IsFalse().Because($"stream at depth {i} should have been collected");
        }

        streamSink.Send(1);

        await Assert.That(streamSink.Node.GetListenersCopy().Count)
            .IsEqualTo(0)
            .Because("the source node should be disconnected once the whole chain is gone");
    }

    // The merge links each of its streams to one node. When the caller drops the merge and its
    // listener, the merge goes, and each stream has no link.
    [Test]
    public async Task AMergeToListIsCollectedOnceDroppedAndUnlistened()
    {
        StreamSink<int>[] streamSinks = [Stream.CreateSink<int>(), Stream.CreateSink<int>(), Stream.CreateSink<int>()];
        List<string> @out = [];

        WeakReference merged = CreateMergeToListAndUnlisten(streamSinks: streamSinks, @out: @out);

        await Assert.That(@out)
            .IsEquivalentTo(expected: ["1,2,3"], ordering: CollectionOrdering.Matching)
            .Because("the merge should have fired while it was listening");

        Collect();

        await Assert.That(merged.IsAlive).IsFalse().Because("nothing should still root a merge that the caller drops");

        foreach (StreamSink<int> streamSink in streamSinks)
        {
            streamSink.Send(4);

            await Assert.That(streamSink.Node.GetListenersCopy().Count)
                .IsEqualTo(0)
                .Because("each stream should no longer be linked to a collected merge");
        }
    }

    // The merge keeps the values of a transaction until it sends them, and no value after that
    // transaction. A merge that kept the value after its transaction keeps it alive.
    [Test]
    public async Task AMergeToListKeepsNoValueAfterItsTransaction()
    {
        StreamSink<object> firstStreamSink = Stream.CreateSink<object>();
        StreamSink<object> secondStreamSink = Stream.CreateSink<object>();
        int sent = 0;

        using IListener listener =
            new[] { firstStreamSink, secondStreamSink }.MergeToList().Listen(list => sent += list.Count);

        WeakReference value = SendAnObjectInOneTransaction(firstStreamSink: firstStreamSink, secondStreamSink: secondStreamSink);

        Collect();

        await Assert.That(sent).IsEqualTo(2);
        await Assert.That(value.IsAlive).IsFalse().Because("the merge should keep no value after its transaction");
    }

    [Test]
    public async Task ListenIsCollectedOnceDropped()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        WeakReference listener = CreateListenerAndDropTheReference(stream: streamSink, @out: @out);

        Collect();

        // Listen roots nothing. The listener from the call is the only thing that holds the
        // handler, thus a caller that drops it gets no more values.
        await Assert.That(listener.IsAlive)
            .IsFalse()
            .Because("a listener should be collected once the caller drops it");

        streamSink.Send(5);

        await Assert.That(@out).IsEmpty().Because("a collected listener should not fire");
    }

    [Test]
    public async Task ListenOnceAsyncWaitsOnAStreamThatOnlyTheWaitHolds()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        // The task holds no listener, and nothing holds the map. Only the root set of the sink
        // keeps the wait.
        Task<int> next = CreateListenOnceAsyncOnAMap(streamSink);

        Collect();
        streamSink.Send(5);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("a source that can fire the stream should hold a wait that no caller holds");

        await Assert.That(await next).IsEqualTo(6);
    }

    // A two-output map holds no listener of its own. Only the root set of the sink keeps the wait on
    // either output, and the wait keeps the map.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ListenOnceAsyncOnEitherOutputOfATwoOutputMapWaitsWhenOnlyTheWaitHoldsIt(bool onTheFirstOutput)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        Task<int> next = CreateListenOnceAsyncOnATwoOutputMap(stream: streamSink, onTheFirstOutput: onTheFirstOutput);

        Collect();
        streamSink.Send(5);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("a source that can fire either output should hold a wait that no caller holds");

        await Assert.That(await next).IsEqualTo(6);
    }

    // The source gets to a two-output map only through a weak view. Thus, a map whose outputs no
    // caller holds goes, and the sweep takes its link out of the source.
    [Test]
    public async Task ATwoOutputMapThatNoCallerHoldsGoes()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        int before = streamSink.Node.GetListenersCopy().Count;

        WeakReference map = CreateTwoOutputMapAndUnlisten(streamSink);

        await Assert.That(await IsCollectedSoon(map))
            .IsTrue()
            .Because("a map whose two outputs no caller holds should go");

        StreamListenerManager.Sweep();

        // The cleanup thread can take the dead map before the sweep above, and release it after. Thus,
        // the check waits for that release, as TheSweepReleasesTheLinksOfAMergeThatLinkedAgain does. A
        // link that leaks stays, and the check then fails.
        SpinWait.SpinUntil(
            condition: () => streamSink.Node.GetListenersCopy().Count == before,
            timeout: TimeSpan.FromSeconds(10));

        await Assert.That(streamSink.Node.GetListenersCopy().Count)
            .IsEqualTo(before)
            .Because("the sweep should take the link of the map out of the source");
    }

    [Test]
    public async Task ACanceledListenOnceAsyncLeavesTheRoot()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        WeakReference mapped = CreateListenOnceAsyncOnAMapAndCancel(streamSink);

        await Assert.That(await IsCollectedSoon(mapped))
            .IsTrue()
            .Because("a cancellation should take the wait out of the root set of the sink, which lives");

        GC.KeepAlive(streamSink);
    }

    [Test]
    public async Task UnlistenReleasesTheListener()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        WeakReference listener = CreateListenerAndUnlisten(stream: streamSink, @out: @out);

        Collect();

        await Assert.That(listener.IsAlive)
            .IsFalse()
            .Because("Unlisten should stop the listener being rooted by the stream");

        streamSink.Send(5);

        await Assert.That(@out).IsEmpty().Because("an unlistened listener should not fire");
    }

    [Test]
    public async Task CollectedStreamsAreReapedFromTheRegistry()
    {
        // StreamListenerManager tracks each stream ever created. Thus, a sweep that does not reap the
        // collected ones lets the registry become larger with no limit. Nothing else here reports that. The
        // node-level tests above succeed in each condition, because Stream.Send prunes dead targets on
        // its own.
        Collect();
        StreamListenerManager.Sweep();
        int before = StreamListenerManager.RegistryCount;

        CreateGarbageStreams(30);

        Collect();
        StreamListenerManager.Sweep();
        int after = StreamListenerManager.RegistryCount;

        await Assert.That(after)
            .IsLessThanOrEqualTo(before)
            .Because("the registry should be back to its previous size once the streams it tracked are collected");
    }

    // The registry asks the first attached link of an operator's output if the output is alive,
    // and not a weak handle to it. That rests on an invariant that no compiler checks: the
    // output holds the action of that link. This builds each operator shape, holds the
    // output, collects, sweeps, and sends. For a shape whose output does not hold that action,
    // the sweep releases the output, and the shape stays silent here. See StreamNode<T>.
    [Test]
    public async Task AliveOperatorStreamsSurviveTheSweep()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        CellSink<int> cellSink = Cell.CreateSink(10);
        CellSink<Stream<int>> selectorCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        CellSink<Cell<int>> cellSelectorCellSink = Cell.CreateSink<Cell<int>>(cellSink);

        CellSink<IReadOnlyList<Stream<int>>> rowsCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<int>>>([firstStreamSink, secondStreamSink]);

        List<string> seen = [];

        string[] tags =
        [
            "map", "filter", "choose", "snapshot", "snapshot latest", "or else", "merge of two types",
            "or else of three", "accum", "calm", "collect", "lift", "lift of a list", "switch s", "switch c",
            "or else of a list in a cell", "merge of a list in a cell", "loop", "split", "map of a cell",
            "lift of two sinks", "first output of a two-output map",
            "second output of a two-output map"
        ];

        List<IListener> listeners =
            Transaction.Run(() =>
                new List<IListener>
                {
                    firstStreamSink.Map(static v => v + 1)
                        .Map(static v => v * 2)
                        .Listen(Mark<int>(seen: seen, tag: "map")),
                    firstStreamSink.Filter(static v => v > 0).Listen(Mark<int>(seen: seen, tag: "filter")),
                    firstStreamSink.Choose(Maybe.Some).Listen(Mark<int>(seen: seen, tag: "choose")),
                    firstStreamSink.Snapshot(cell: cellSink, f: static (v, w) => v + w)
                        .Listen(Mark<int>(seen: seen, tag: "snapshot")),
                    firstStreamSink.SnapshotLatest(cell: cellSink, f: static (v, w) => v + w)
                        .Listen(Mark<int>(seen: seen, tag: "snapshot latest")),
                    firstStreamSink.OrElse(secondStreamSink).Listen(Mark<int>(seen: seen, tag: "or else")),
                    firstStreamSink.Merge(secondStreamSink)
                        .Listen(Mark<(Maybe<int>, Maybe<int>)>(seen: seen, tag: "merge of two types")),
                    new[] { firstStreamSink, secondStreamSink, Stream.Never<int>() }.OrElse()
                        .Listen(Mark<int>(seen: seen, tag: "or else of three")),
                    firstStreamSink.Accum(initialState: 0, f: static (v, total) => total + v)
                        .Listen(Mark<int>(seen: seen, tag: "accum")),
                    firstStreamSink.Calm().Listen(Mark<int>(seen: seen, tag: "calm")),
                    firstStreamSink.Collect(initialState: 0, f: static (v, state) => (v, state + 1))
                        .Listen(Mark<int>(seen: seen, tag: "collect")),
                    cellSink.Map(static v => v + 1).Lift(cell2: cellSink, f: static (x, y) => x + y)
                        .Listen(Mark<int>(seen: seen, tag: "lift")),
                    new[] { cellSink, cellSink.Map(static v => v) }.Lift()
                        .Listen(Mark<IReadOnlyList<int>>(seen: seen, tag: "lift of a list")),
                    selectorCellSink.SwitchS().Listen(Mark<int>(seen: seen, tag: "switch s")),
                    cellSelectorCellSink.SwitchC().Listen(Mark<int>(seen: seen, tag: "switch c")),
                    rowsCellSink.OrElseStreams(static stream => stream)
                        .Listen(Mark<int>(seen: seen, tag: "or else of a list in a cell")),
                    rowsCellSink.MergeStreams(static stream => stream)
                        .Listen(Mark<IReadOnlyCollection<int>>(seen: seen, tag: "merge of a list in a cell")),
                    Stream.Loop<int>().WithoutCaptures(_ => firstStreamSink.Map(static v => v * 3))
                        .Listen(Mark<int>(seen: seen, tag: "loop")),
                    Operational.Split<int, int[]>(firstStreamSink.Map(static v => new[] { v }))
                        .Listen(Mark<int>(seen: seen, tag: "split")),
                    cellSink.Map(static v => v + 1).Listen(Mark<int>(seen: seen, tag: "map of a cell")),
                    cellSink.Lift(cell2: Cell.Constant(1), f: static (x, y) => x + y)
                        .Listen(Mark<int>(seen: seen, tag: "lift of two sinks")),

                    // A caller holds only one output of each map. That output holds the map and the link.
                    TwoOutputMap<int, int>
                        .Make(sourceStream: firstStreamSink, f: static v => v, predicate: static _ => true)
                        .AllStream.Listen(Mark<int>(seen: seen, tag: "first output of a two-output map")),
                    TwoOutputMap<int, int>
                        .Make(sourceStream: firstStreamSink, f: static v => v, predicate: static _ => true)
                        .ChosenStream.Listen(Mark<int>(seen: seen, tag: "second output of a two-output map"))
                });

        // The cell listens fired at the construction. Only what fires after the sweep counts.
        seen.Clear();

        Collect();
        StreamListenerManager.Sweep();

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(2);
        });

        cellSink.Send(20);

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(seen.Distinct())
            .IsEquivalentTo(expected: tags, ordering: CollectionOrdering.Any)
            .Because("every operator output a caller holds should still fire after a collection and a sweep");
    }

    // A map or a lift is its own node, and links its inputs into it. The registry stops those links
    // when nothing holds the derived cell, whether or not a caller asked for its updates. This reads
    // the source node after the sweep and before any send, because a send prunes a dead target by
    // itself.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ADerivedCellReleasesItsLinksOnceDropped(bool readTheUpdates)
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        Node<int> source = cellSink.Updates().Node;
        int before = source.GetListenersCopy().Count;

        (WeakReference map, WeakReference lift) =
            CreateDerivedCells(sourceCell: cellSink, readTheUpdates: readTheUpdates);

        await Assert.That(source.GetListenersCopy().Count).IsEqualTo(before + 2).Because("the map and the lift link in");

        Collect();
        StreamListenerManager.Sweep();

        await Assert.That(map.IsAlive).IsFalse().Because("the map should have been collected");
        await Assert.That(lift.IsAlive).IsFalse().Because("the lift should have been collected");

        // Each collection also wakes the cleanup thread. That thread can take the collected
        // entries from the registry before this sweep does, and stop their links a short time
        // later. Thus, the count can stay high for a short time after this sweep returns.
        int count = source.GetListenersCopy().Count;

        for (int attempt = 0; attempt < 100 && count != before; attempt++)
        {
            await Task.Delay(millisecondsDelay: 10, cancellationToken: CancellationToken.None);
            StreamListenerManager.Sweep();
            count = source.GetListenersCopy().Count;
        }

        await Assert.That(count)
            .IsEqualTo(before)
            .Because("the sweep should stop the links of a collected map and lift");
    }

    // B138: a fold from AccumLazy or CollectLazy kept its lazy initial state for life. That sample
    // kept the cell that it read, thus each fold kept the fold before it. A reset that replaced the
    // fold left the old folds alive and linked to the source. Now only the fold that the switch
    // selects stays linked.
    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(true, true)]
    public async Task AFoldFromALazySampleThatAResetReplacesIsCollected(bool collect, bool throughAFunction)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        StreamSink<int> resetStreamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        IListener listener = CreateFoldsThatResetsReplace(
            stream: streamSink,
            resetStream: resetStreamSink,
            collect: collect,
            throughAFunction: throughAFunction,
            @out: @out);

        for (int i = 0; i < FoldResets; i++)
        {
            streamSink.Send(1);
            resetStreamSink.Send(i);
        }

        int count = await CountLinksAfterTheSweep(streamSink.Node);

        await Assert.That(count).IsEqualTo(1).Because("only the fold that the switch selects should stay linked");

        // Each fold starts from the value of the fold before it, thus the value counts each send.
        streamSink.Send(1);

        // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(@out[@out.Count - 1]).IsEqualTo(FoldResets + 1);

        listener.Dispose();
    }

    // A transaction that commits gives its list of links to activate to the next transaction. Each
    // link holds its source node and its target node. Thus, the list must go back empty, or the
    // spare keeps the graph of the transaction before alive after nothing else holds it.
    [Test]
    public async Task TheGraphOfACommittedTransactionDoesNotStayAliveAfterItIsDropped()
    {
        WeakReference source = CreateASinkAndAMapOfIt();

        // The registry holds the link until a sweep stops it. The cleanup thread can also do the
        // sweep a short time after this one returns.
        for (int attempt = 0; attempt < 100 && source.IsAlive; attempt++)
        {
            Collect();
            StreamListenerManager.Sweep();
            await Task.Delay(millisecondsDelay: 10, cancellationToken: CancellationToken.None);
            Collect();
        }

        await Assert.That(source.IsAlive).IsFalse().Because("nothing should hold the sink or its map");
    }

    // The stream of the updates of a derived cell holds the derivation, and the derivation lets the
    // cell go when the stream comes. A listener on that stream must keep the link from the
    // source after the garbage collector removes the cell, and must not keep the cell.
    [Test]
    public async Task AListenerOnTheUpdatesOfADerivedCellOutlivesTheCell()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        List<int> @out = [];

        (WeakReference cell, IListener listener) = CreateMapAndListenToItsUpdates(sourceCell: cellSink, @out: @out);

        Collect();
        StreamListenerManager.Sweep();
        cellSink.Send(5);
        listener.Dispose();

        await Assert.That(cell.IsAlive).IsFalse().Because("only the stream of the updates is held");
        await Assert.That(@out).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
    }

    // The sweep reads a registered node's first attached listener out of any lock. Before, the node
    // registered before it stored that listener. A sweep in that window found no listener and no
    // handle, and read the stream as dead. Its release then stopped the listener that the attach
    // stored after that: the link of a live stream. A sweeper thread here runs the sweep without
    // pause while the test builds chains, and each chain must fire.
    [Test]
    public async Task AStreamBuiltWhileTheSweepRunsKeepsItsLinks()
    {
        StrongBox<bool> stop = new(false);

        Thread sweeper =
            new(() =>
            {
                while (!Volatile.Read(ref stop.Value))
                {
                    StreamListenerManager.Sweep();
                }
            }) { IsBackground = true, Name = "sweeper" };

        sweeper.Start();
        List<int> seen = [];

        for (int round = 0; round < 300; round++)
        {
            StreamSink<int> streamSink = Stream.CreateSink<int>();

            Stream<int> tailStream =
                Transaction.Run(() =>
                {
                    Stream<int> chainStream = streamSink;

                    for (int i = 0; i < 100; i++)
                    {
                        chainStream = chainStream.Map(static v => v + 1);
                    }

                    return chainStream;
                });

            using (tailStream.Listen(seen.Add))
            {
                streamSink.Send(round);
            }
        }

        Volatile.Write(location: ref stop.Value, value: true);
        sweeper.Join();

        await Assert.That(seen.Count)
            .IsEqualTo(300)
            .Because("a chain built while the sweep runs must keep every link");
    }

    [Test]
    public async Task ListenOnceIsCollectedOnceDropped()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        WeakReference listener = CreateListenOnceAndDropTheReference(stream: streamSink, @out: @out);

        Collect();

        // ListenOnce roots nothing, thus the listener from the call is the only thing that holds
        // the handler. A caller that drops it loses that firing.
        await Assert.That(listener.IsAlive)
            .IsFalse()
            .Because("a one-shot listener should be collected once the caller drops it");

        streamSink.Send(5);

        await Assert.That(@out).IsEmpty().Because("a collected one-shot listener should not fire");
    }

    [Test]
    public async Task RootableListenerIsCollectedOnceDroppedBeforeRoot()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        WeakReference listener = CreateRootableListener(stream: streamSink, @out: @out, root: false);

        Collect();

        await Assert.That(listener.IsAlive)
            .IsFalse()
            .Because("a rootable listener should root nothing until Root");

        streamSink.Send(5);

        await Assert.That(@out).IsEmpty().Because("a collected rootable listener should not fire");
    }

    [Test]
    public async Task RootableListenerKeepsFiringOnceDroppedAfterRoot()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        WeakReference listener = CreateRootableListener(stream: streamSink, @out: @out, root: true);

        Collect();

        await Assert.That(listener.IsAlive)
            .IsTrue()
            .Because("a rooted listener should stay rooted until its first firing");

        streamSink.Send(5);
        streamSink.Send(6);

        await Assert.That(@out)
            .IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching)
            .Because("a rooted one-shot listener should fire exactly one time");
    }

    [Test]
    public async Task RootableListenerReleasesItsRootAfterTheFirstFiring()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        WeakReference listener = CreateRootableListenerAndFire(streamSink: streamSink, @out: @out);

        Collect();

        await Assert.That(listener.IsAlive)
            .IsFalse()
            .Because("a rooted listener should stop rooting itself when it stops listening");

        await Assert.That(@out)
            .IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching)
            .Because("the one firing should have arrived before the listener stopped");
    }

    [Test]
    public async Task RootableListenerIgnoresRootAfterUnlisten()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        // A cancellation can stop the listener before the async roots it. A Root after that
        // must not put the listener that stopped in the set, because nothing removes it again.
        WeakReference listener = CreateRootableListenerUnlistenAndRoot(stream: streamSink, @out: @out);

        Collect();

        await Assert.That(listener.IsAlive)
            .IsFalse()
            .Because("a Root after Unlisten should not root the listener");
    }

    [Test]
    public async Task ListenOnceAsyncReleasesTheStreamWhenItsTaskCompletes()
    {
        // The token lives longer than the stream. Its registration holds the listener, which holds
        // the stream, until the task completes.
        using CancellationTokenSource cts = new();
        (WeakReference stream, Task<int> task) = CreateListenOnceAsyncAndFire(cts.Token);

        await Assert.That(await task).IsEqualTo(1);

        await Assert.That(await IsCollectedSoon(stream))
            .IsTrue()
            .Because("a cancellation token that lives on should not root the stream after the task completes");
    }

    // The tests from here to the helpers are for the keep-alive sets. ListenOnceAsync is the one
    // caller that roots a listener. Its task holds no listener and no stream. Thus, a wait that the
    // garbage collector removed leaves a task that does not complete, and each test reads
    // IsCompleted before it awaits the task.

    [Test]
    public async Task AWaitOnALiftOutlivesTheFirstRoot()
    {
        CellSink<int> keptCellSink = Cell.CreateSink(2);

        Task<int> next = CreateLiftWithADroppedFirstRoot(keptCellSink);

        Collect();
        keptCellSink.Send(10);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("the root that lives should hold the wait, whichever input of the lift it feeds");

        await Assert.That(await next).IsEqualTo(11);
    }

    [Test]
    public async Task AWaitOnAMergeOutlivesTheLeftRoot()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateMergeWithADroppedLeftRoot(keptStreamSink);

        Collect();
        keptStreamSink.Send(10);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("the root that lives should hold the wait, whichever side of the merge it feeds");

        await Assert.That(await next).IsEqualTo(10);
    }

    // A chain of merges over more roots than one set opens holds its roots in sets of sets.
    // The root that lives is in the deepest set, in a middle one, or in the last one.
    [Test]
    [Arguments(0)]
    [Arguments(MergesInALongChain / 2)]
    [Arguments(MergesInALongChain - 1)]
    public async Task AWaitOnALongChainOfMergesOutlivesEachRootButOne(int keptIndex)
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateALongChainOfMergesWithOneKeptRoot(keptStream: keptStreamSink, keptIndex: keptIndex);

        Collect();
        keptStreamSink.Send(10);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("the root that lives should hold the wait, at each depth of the sets of the chain");

        await Assert.That(await next).IsEqualTo(10);
    }

    [Test]
    public async Task ACanceledWaitOnALongChainOfMergesLeavesEveryRoot()
    {
        StreamSink<int>[] roots = [.. Enumerable.Range(start: 0, count: MergesInALongChain).Select(static _ => Stream.CreateSink<int>())];

        WeakReference merged = CreateWaitOnALongChainOfMergesAndCancel(roots);

        await Assert.That(await IsCollectedSoon(merged))
            .IsTrue()
            .Because("no root should hold a wait after a cancellation, at each depth of the sets of the chain");

        GC.KeepAlive(roots);
    }

    [Test]
    public async Task AWaitOnASwitchOutlivesTheOuterRoot()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateSwitchOfAConstantCell(keptStreamSink);

        Collect();
        keptStreamSink.Send(10);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("the root of the selected inner should hold the wait when nothing holds the outer cell");

        await Assert.That(await next).IsEqualTo(10);
    }

    [Test]
    public async Task AWaitOnASwitchLeavesTheInnerTheSwitchLeft()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();

        WeakReference switched = CreateSwitchThenSelectADroppedInner(firstStreamSink);

        Collect();

        await Assert.That(switched.IsAlive)
            .IsFalse()
            .Because("an inner stream the switch left should no longer hold the wait");

        GC.KeepAlive(firstStreamSink);
    }

    [Test]
    public async Task ACanceledWaitOnALiftLeavesEveryRoot()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(2);

        WeakReference updates = CreateWaitOnALiftAndCancel(firstCell: firstCellSink, secondCell: secondCellSink);

        await Assert.That(await IsCollectedSoon(updates))
            .IsTrue()
            .Because("no root should hold a wait after a cancellation, however many roots the lift has");

        GC.KeepAlive(firstCellSink);
        GC.KeepAlive(secondCellSink);
    }

    [Test]
    public async Task AWaitInALoopThroughASwitchOutlivesTheLoop()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateWaitInALoopThroughASwitch(keptStreamSink);

        Collect();
        keptStreamSink.Send(1);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("the sink should hold the wait when nothing holds the loop that the switches go through");

        await Assert.That(await next).IsEqualTo(1);
    }

    // A loop is a root with a set of its own, and a stream made from the loop stream uses that
    // set. Nothing holds that set but the stream that closes the loop, which gives it to its roots.
    // In each of the next tests, the wait is on a map of the loop stream. Thus, only the set of the
    // loop roots the wait.

    [Test]
    public async Task AWaitOnALoopStreamOutlivesTheLoop()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateWaitOnALoopStream(keptStreamSink);

        Collect();
        keptStreamSink.Send(1);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("the root of the stream that closes a loop should hold the set of the loop, which holds the wait");

        await Assert.That(await next).IsEqualTo(10);
    }

    [Test]
    public async Task AWaitOnALoopedCellOutlivesTheLoop()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateWaitOnALoopedCell(keptStreamSink);

        Collect();
        keptStreamSink.Send(1);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("the root of the cell that closes a loop should hold the set of the loop, which holds the wait");

        await Assert.That(await next).IsEqualTo(10);
    }

    [Test]
    public async Task AWaitOnALoopThatASwitchClosesFollowsTheSwitch()
    {
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateWaitOnALoopThatASwitchClosesThenSelect(secondStreamSink);

        Collect();
        secondStreamSink.Send(1);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("the root of the inner that the switch selects now should hold the set of the loop");

        await Assert.That(await next).IsEqualTo(10);
    }

    [Test]
    public async Task AWaitOnALoopThatASwitchClosesLeavesTheInnerTheSwitchLeft()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();

        WeakReference fromLoop = CreateWaitOnALoopThatASwitchClosesThenSelectADroppedInner(firstStreamSink);

        Collect();

        await Assert.That(fromLoop.IsAlive)
            .IsFalse()
            .Because("an inner stream the switch left should no longer hold the set of the loop");

        GC.KeepAlive(firstStreamSink);
    }

    // The set of a loop goes to the roots of the stream that closes the loop. It goes when it gets
    // its first target, and not at the close. Each of the next tests gives a set its first target
    // in a different way. The ways are a wait before the close, a wait on a merge, a wait on a
    // switch, and the set of a second loop. More ways are the move of a switch with one
    // registration and with two, and a long chain of loops. Two more tests are for a set that is
    // in the roots.

    [Test]
    public async Task AWaitOnALoopStreamBeforeItsCloseOutlivesTheLoop()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateWaitOnALoopStreamBeforeItsClose(keptStreamSink);

        Collect();
        keptStreamSink.Send(1);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("a set that has a wait when its loop closes should go to the roots at the close");

        await Assert.That(await next).IsEqualTo(10);
    }

    [Test]
    public async Task AWaitOnAMergeOfALoopStreamOutlivesTheLoop()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateWaitOnAMergeOfALoopStream(keptStreamSink);

        Collect();
        keptStreamSink.Send(1);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("a set that gets its first target from a merge should go to its roots");

        await Assert.That(await next).IsEqualTo(10);
    }

    [Test]
    public async Task AWaitOnASwitchThatSelectsALoopStreamOutlivesTheLoop()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateWaitOnASwitchThatSelectsALoopStream(keptStreamSink);

        Collect();
        keptStreamSink.Send(1);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("a set that gets its first target from a registration should go to its roots");

        await Assert.That(await next).IsEqualTo(10);
    }

    [Test]
    public async Task AWaitOnALoopThatASecondLoopFeedsOutlivesTheLoops()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateWaitOnALoopThatASecondLoopFeeds(keptStreamSink);

        Collect();
        keptStreamSink.Send(1);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("the set of a loop is the first target of the set of the loop that feeds it, which should then go to its roots");

        await Assert.That(await next).IsEqualTo(100);
    }

    [Test]
    public async Task AWaitThatASwitchMovesToALoopOutlivesTheLoop()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateWaitThatASwitchMovesToALoop(keptStreamSink);

        Collect();
        keptStreamSink.Send(1);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("a set that gets its first target at the move of a switch should go to its roots at that move");

        await Assert.That(await next).IsEqualTo(10);
    }

    [Test]
    public async Task TwoWaitsThatASwitchMovesToALoopOutliveTheLoop()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        (Task<int> first, Task<int> second) = CreateTwoWaitsThatASwitchMovesToALoop(keptStreamSink);

        Collect();
        keptStreamSink.Send(1);

        await Assert.That(first.IsCompleted && second.IsCompleted)
            .IsTrue()
            .Because("a set that gets its first target at a move of two registrations should go to its roots at that move");

        await Assert.That(await first + await second).IsEqualTo(20);
    }

    [Test]
    public async Task AWaitOnALongChainOfLoopsOutlivesTheLoops()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        Task<int> next = CreateWaitOnAChainOfLoops(sourceStream: keptStreamSink, length: 20_000);

        Collect();
        keptStreamSink.Send(1);

        await Assert.That(next.IsCompleted)
            .IsTrue()
            .Because("each set in the chain is the first target of the next set, and each should go to its roots");

        await Assert.That(await next).IsEqualTo(1);
    }

    [Test]
    public async Task ASecondWaitOnALoopStreamOutlivesTheLoop()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        (Task<int> first, Task<int> second) = CreateTwoWaitsOnALoopStreamInTurn(keptStreamSink);

        Collect();
        keptStreamSink.Send(2);

        await Assert.That(await first).IsEqualTo(10);

        await Assert.That(second.IsCompleted)
            .IsTrue()
            .Because("the set of a loop should stay in the roots after its first wait fired");

        await Assert.That(await second).IsEqualTo(30);
    }

    [Test]
    public async Task ASetOfALoopInTheRootsDoesNotHoldTheOtherRootsOfTheLoop()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        (Task<int> fired, WeakReference fromOther) = CreateWaitOnTheSecondRootOfALoopThatHadAWait(keptStreamSink);

        await Assert.That(await fired).IsEqualTo(10);

        await Assert.That(await IsCollectedSoon(fromOther))
            .IsTrue()
            .Because("a set that is in the roots should not hold the way to them, which holds each wait of each root");

        GC.KeepAlive(keptStreamSink);
    }

    // A set that gets its first target stays in a queue until the call that gave the target is done
    // with its walks. That call then gives the set to its roots. A set that stays in the queue is
    // held for good, with each wait in it. Thus, each of the next tests drops the source of a
    // wait, and expects that nothing holds the source after that. Each test is one way to a first
    // target.

    [Test]
    public async Task NothingHoldsAWaitOnALoopStreamAfterItsSourceIsDropped() =>
        await AssertThatNothingHoldsTheSource(static sourceStream => CreateWaitOnALoopStream(sourceStream));

    [Test]
    public async Task NothingHoldsAWaitFromBeforeTheCloseOfALoopAfterItsSourceIsDropped() =>
        await AssertThatNothingHoldsTheSource(static
            sourceStream => CreateWaitOnALoopStreamBeforeItsClose(sourceStream));

    [Test]
    public async Task NothingHoldsAWaitOnAMergeOfALoopStreamAfterItsSourceIsDropped() =>
        await AssertThatNothingHoldsTheSource(static sourceStream => CreateWaitOnAMergeOfALoopStream(sourceStream));

    [Test]
    public async Task NothingHoldsAWaitOnASwitchThatSelectsALoopStreamAfterItsSourceIsDropped() =>
        await AssertThatNothingHoldsTheSource(static sourceStream =>
            CreateWaitOnASwitchThatSelectsALoopStream(sourceStream));

    [Test]
    public async Task NothingHoldsAWaitThatASwitchMovesToALoopAfterItsSourceIsDropped() =>
        await AssertThatNothingHoldsTheSource(static sourceStream => CreateWaitThatASwitchMovesToALoop(sourceStream));

    [Test]
    public async Task NothingHoldsTwoWaitsThatASwitchMovesToALoopAfterTheirSourceIsDropped() =>
        await AssertThatNothingHoldsTheSource(static
            sourceStream => CreateTwoWaitsThatASwitchMovesToALoop(sourceStream));

    [Test]
    public async Task NothingHoldsAWaitOnAChainOfLoopsAfterItsSourceIsDropped() =>
        await AssertThatNothingHoldsTheSource(static sourceStream =>
            CreateWaitOnAChainOfLoops(sourceStream: sourceStream, length: 3));

    private static async Task AssertThatNothingHoldsTheSource(Func<Stream<int>, object> startWait)
    {
        WeakReference source = CreateSourceOfAWait(startWait);

        await Assert.That(await IsCollectedSoon(source))
            .IsTrue()
            .Because("each set that got a target should be in its roots and not in the queue, and nothing holds the roots");
    }

    // With no wait, the set of a loop has no target. Thus, no root holds it, and no switch holds it.

    [Test]
    public async Task ALoopWithNoWaitLeavesNothingInTheRootOfTheStreamThatClosesIt()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        WeakReference set = CreateSetOfALoopWithNoWait(keptStreamSink);

        await Assert.That(await IsCollectedSoon(set))
            .IsTrue()
            .Because("a set with no target keeps nothing alive, thus the root should not hold it");

        GC.KeepAlive(keptStreamSink);
    }

    [Test]
    public async Task ALoopWithNoWaitThatASwitchClosesLeavesNothingInTheSwitch()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectedCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        Stream<int> switchedStream = selectedCellSink.SwitchS();

        WeakReference set = CreateSetOfALoopWithNoWait(switchedStream);

        await Assert.That(await IsCollectedSoon(set))
            .IsTrue()
            .Because("a set with no target needs no registration, thus the switch should hold nothing of the loop");

        GC.KeepAlive(firstStreamSink);
        GC.KeepAlive(selectedCellSink);
        GC.KeepAlive(switchedStream);
    }

    [Test]
    public async Task ACanceledWaitInALoopThroughASwitchLeavesTheRoot()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();

        WeakReference updates = CreateWaitInALoopThroughASwitchAndCancel(keptStreamSink);

        await Assert.That(await IsCollectedSoon(updates))
            .IsTrue()
            .Because("no root should hold a wait after a cancellation, when the keep-alive set of a switch reaches itself");

        GC.KeepAlive(keptStreamSink);
    }

    [Test]
    public async Task ACanceledWaitLeavesEachRootAfterASwitchInTheLoopMovesOutOfIt()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        CellSink<bool> inLoopCellSink = Cell.CreateSink(true);

        WeakReference first =
            CreateThreeSwitchLoopMoveAndCancel(
                keptStream: keptStreamSink,
                otherStream: otherStreamSink,
                inLoopCellSink: inLoopCellSink);

        await Assert.That(await IsCollectedSoon(first))
            .IsTrue()
            .Because("no root should hold a wait after a cancellation, when a switch in its loop moved out of the loop before");

        GC.KeepAlive(keptStreamSink);
        GC.KeepAlive(otherStreamSink);
        GC.KeepAlive(inLoopCellSink);
    }

    [Test]
    public async Task AListenerIsCollectedOnceDroppedWhileASwitchInTheLoopMoves()
    {
        StreamSink<int> keptStreamSink = Stream.CreateSink<int>();
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        CellSink<bool> inLoopCellSink = Cell.CreateSink(true);
        List<string> seen = [];

        // The wait stays until the last send of the test, because its filter passes only that
        // value. Thus, its registration passes the switches in the loop, and each move of the
        // second switch walks it again.
        (Task<int> wait, WeakReference[] dropped) =
            CreateThreeSwitchLoopWithAWaitAndListeners(
                keptStreamSink: keptStreamSink,
                otherStreamSink: otherStreamSink,
                inLoopCellSink: inLoopCellSink,
                seen: seen);

        inLoopCellSink.Send(false);
        inLoopCellSink.Send(true);
        Collect();
        seen.Clear();
        keptStreamSink.Send(1);
        inLoopCellSink.Send(false);
        otherStreamSink.Send(2);
        bool anyAlive = dropped.Any(static w => w.IsAlive);

        bool completedEarly = wait.IsCompleted;
        inLoopCellSink.Send(true);
        keptStreamSink.Send(LastValue);

        await Assert.That(anyAlive)
            .IsFalse()
            .Because("a keep-alive registration that passes a switch should not hold a listener that the caller dropped, its handler, or a stream that only that listener holds");

        await Assert.That(seen)
            .IsEmpty()
            .Because("the handler of a listener that was collected should not run");

        await Assert.That(completedEarly).IsFalse().Because("the wait should be there for the whole test");

        await Assert.That(wait.IsCompleted)
            .IsTrue()
            .Because("the roots should hold the wait through each move of the switch, or this test shows nothing");
    }

    // Each of these runs in its own non-inlined method. Thus, the locals are out of scope before
    // the caller collects, at each decision the JIT makes about what to keep in memory.

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CreateGarbageStreams(int count)
    {
        for (int i = 0; i < count; i++)
        {
            StreamSink<int> streamSink = Stream.CreateSink<int>();
            Stream<int> mappedStream = streamSink.Map(static v => v + 1);

            IListener listener =
                mappedStream.Listen(static _ =>
                {
                });

            listener.Dispose();
        }
    }

    // ReSharper disable SuggestBaseTypeForParameter - CA1859 asks for the concrete types, which the one caller gives.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateMergeToListAndUnlisten(StreamSink<int>[] streamSinks, List<string> @out)
    // ReSharper restore SuggestBaseTypeForParameter
    {
        Stream<IReadOnlyList<int>> mergedStream = streamSinks.MergeToList();
        IListener listener = mergedStream.Listen(list => @out.Add(string.Join(separator: ",", values: list)));

        Transaction.RunVoid(() =>
        {
            for (int i = 0; i < streamSinks.Length; i++)
            {
                streamSinks[i].Send(i + 1);
            }
        });

        listener.Dispose();

        return new WeakReference(mergedStream);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SendAnObjectInOneTransaction(StreamSink<object> firstStreamSink, StreamSink<object> secondStreamSink)
    {
        object value = new();

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(value);
            secondStreamSink.Send(new object());
        });

        return new WeakReference(value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateMappedStreamAndUnlisten(StreamSink<int> streamSink, ICollection<string> @out)
    {
        Stream<string> mappedStream = streamSink.Map(static x => (x + 2).ToString());
        IListener listener = mappedStream.Listen(@out.Add);
        streamSink.Send(1);
        listener.Dispose();
        return new WeakReference(mappedStream);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] CreateChainAndUnlisten(Stream<int> stream, int depth)
    {
        List<WeakReference> chain = [];
        Stream<int> currentStream = stream;

        for (int i = 0; i < depth; i++)
        {
            currentStream = currentStream.Map(static v => v + 1);
            chain.Add(new WeakReference(currentStream));
        }

        IListener listener =
            currentStream.Listen(static _ =>
            {
            });

        listener.Dispose();
        return [.. chain];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateListenerAndDropTheReference(Stream<int> stream, ICollection<int> @out)
    {
        IListener listener = stream.Listen(@out.Add);
        return new WeakReference(listener);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateListenOnceAndDropTheReference(Stream<int> stream, ICollection<int> @out)
    {
        IListener listener = stream.ListenOnce(@out.Add);
        return new WeakReference(listener);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateRootableListener(Stream<int> stream, ICollection<int> @out, bool root)
    {
        IRootableListener listener = stream.ListenOnceRootableImpl(@out.Add);

        if (root)
        {
            listener.Root();
        }

        return new WeakReference(listener);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateRootableListenerAndFire(StreamSink<int> streamSink, ICollection<int> @out)
    {
        IRootableListener listener = streamSink.ListenOnceRootableImpl(@out.Add);
        listener.Root();
        streamSink.Send(1);
        return new WeakReference(listener);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateRootableListenerUnlistenAndRoot(Stream<int> stream, ICollection<int> @out)
    {
        IRootableListener listener = stream.ListenOnceRootableImpl(@out.Add);
        listener.Dispose();
        listener.Root();
        return new WeakReference(listener);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Stream, Task<int> Task) CreateListenOnceAsyncAndFire(CancellationToken token)
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Task<int> task = streamSink.ListenOnceAsync(token);
        streamSink.Send(1);
        return (new WeakReference(streamSink), task);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateListenerAndUnlisten(Stream<int> stream, ICollection<int> @out)
    {
        IListener listener = stream.Listen(@out.Add);
        listener.Dispose();
        return new WeakReference(listener);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateListenOnceAsyncOnAMap(Stream<int> stream) =>
        stream.Map(static v => v + 1).ListenOnceAsync();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateListenOnceAsyncOnATwoOutputMap(Stream<int> stream, bool onTheFirstOutput)
    {
        TwoOutputMap<int, int> map =
            TwoOutputMap<int, int>.Make(sourceStream: stream, f: static v => v + 1, predicate: static _ => true);

        return (onTheFirstOutput ? map.AllStream : map.ChosenStream).ListenOnceAsync();
    }

    // The map stays linked: a listener on each output, and no firing after the unlisten.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateTwoOutputMapAndUnlisten(Stream<int> stream)
    {
        TwoOutputMap<int, int> map =
            TwoOutputMap<int, int>.Make(sourceStream: stream, f: static v => v + 1, predicate: static _ => true);

        map.AllStream.Listen(static _ => { }).Dispose();
        map.ChosenStream.Listen(static _ => { }).Dispose();

        return new WeakReference(map);
    }

    // The sink lives, and its root set holds the wait until the cancellation.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateListenOnceAsyncOnAMapAndCancel(Stream<int> stream)
    {
        using CancellationTokenSource cts = new();
        Stream<int> mappedStream = stream.Map(static v => v + 1);
        _ = mappedStream.ListenOnceAsync(cts.Token);
        cts.Cancel();
        return new WeakReference(mappedStream);
    }

    // The wait is on the updates. The value stream of a cell fires in the transaction that listens,
    // and that firing completes a wait immediately.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateLiftWithADroppedFirstRoot(Cell<int> keptCell)
    {
        CellSink<int> droppedCellSink = Cell.CreateSink(1);
        return droppedCellSink.Lift(cell2: keptCell, f: static (x, y) => x + y).Updates().ListenOnceAsync();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateMergeWithADroppedLeftRoot(Stream<int> keptStream)
    {
        StreamSink<int> droppedStreamSink = Stream.CreateSink<int>();
        return droppedStreamSink.OrElse(keptStream).ListenOnceAsync();
    }

    // More roots than three sets at the limit hold, thus the sets of the chain nest three deep.
    private const int MergesInALongChain = 100;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateALongChainOfMergesWithOneKeptRoot(Stream<int> keptStream, int keptIndex)
    {
        Stream<int> mergedStream = keptIndex == 0 ? keptStream : Stream.CreateSink<int>();

        for (int index = 1; index < MergesInALongChain; index++)
        {
            mergedStream = mergedStream.OrElse(index == keptIndex ? keptStream : Stream.CreateSink<int>());
        }

        return mergedStream.ListenOnceAsync();
    }

    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which the one caller gives.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateWaitOnALongChainOfMergesAndCancel(StreamSink<int>[] roots)
    {
        using CancellationTokenSource cts = new();
        Stream<int> mergedStream = roots[0];

        for (int index = 1; index < roots.Length; index++)
        {
            mergedStream = mergedStream.OrElse(roots[index]);
        }

        _ = mergedStream.ListenOnceAsync(cts.Token);
        cts.Cancel();
        return new WeakReference(mergedStream);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateSwitchOfAConstantCell(Stream<int> keptStream) =>
        Cell.Constant(keptStream).SwitchS().ListenOnceAsync();

    // The first inner lives, and the switch leaves it for an inner that nothing holds. After that,
    // only a root set of the first inner can hold the wait and the switch.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateSwitchThenSelectADroppedInner(Stream<int> firstStream)
    {
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectedCellSink = Cell.CreateSink(firstStream);
        Stream<int> switchedStream = selectedCellSink.SwitchS();
        _ = switchedStream.ListenOnceAsync();
        selectedCellSink.Send(secondStreamSink);
        return new WeakReference(switchedStream);
    }

    // An object that switches onto a stream from its own output, and a second switch whose outer
    // depends on that loop. The keep-alive set of each switch reaches itself through the loop.
    private static Cell<int> LoopThroughASwitch(Stream<int> keptStream) =>
        Transaction.Run(() =>
                ForwardReference<Looped>.WithoutCaptures(reference =>
                {
                    Stream<int> fromLoopStream = reference.Map(static l => l.Output).SwitchS();

                    Cell<int> totalCell =
                        fromLoopStream.OrElse(keptStream).Accum(initialState: 0, f: static (x, sum) => sum + x);

                    Stream<int> outputStream = totalCell.Map(_ => keptStream).SwitchS();
                    return new Looped(outputStream: outputStream.Filter(static x => x < 0), totalCell: totalCell);
                }))
            .Total;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateWaitInALoopThroughASwitch(Stream<int> keptStream) =>
        LoopThroughASwitch(keptStream).Updates().ListenOnceAsync();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateWaitInALoopThroughASwitchAndCancel(Stream<int> keptStream)
    {
        using CancellationTokenSource cts = new();
        Stream<int> updatesStream = LoopThroughASwitch(keptStream).Updates();
        _ = updatesStream.ListenOnceAsync(cts.Token);
        cts.Cancel();
        return new WeakReference(updatesStream);
    }

    // A running total in a loop that the given stream feeds. The result is a map of the loop stream.
    private static Stream<int> MapOfALoopStream(Stream<int> sourceStream) =>
        Stream.Loop<int>()
            .WithCaptures(l =>
                (Stream: sourceStream.Snapshot(cell: l.Hold(0), f: static (n, o) => n + o),
                    Captures: l.Map(static v => v * 10)))
            .Captures;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateWaitOnALoopStream(Stream<int> keptStream) =>
        MapOfALoopStream(keptStream).ListenOnceAsync();

    // The same total in a cell loop. The wait is on a map of the updates of the looped cell.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateWaitOnALoopedCell(Stream<int> keptStream) =>
        Cell.Loop<int>()
            .WithCaptures(l =>
                (Cell: keptStream.Snapshot(cell: l, f: static (n, o) => n + o).Hold(0),
                    Captures: l.Updates().Map(static v => v * 10)))
            .Captures
            .ListenOnceAsync();

    // A switch feeds the loop, thus the set of the loop goes to the roots that the switch reaches
    // now. The switch moves to the inner that the caller keeps, and nothing holds the first inner
    // or the outer cell after that.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateWaitOnALoopThatASwitchClosesThenSelect(Stream<int> secondStream)
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectedCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        Task<int> next = MapOfALoopStream(selectedCellSink.SwitchS()).ListenOnceAsync();
        selectedCellSink.Send(secondStream);
        return next;
    }

    // The switch leaves the inner that the caller keeps for an inner that nothing holds. After that,
    // only a root set of the first inner can hold the set of the loop, and with it the wait.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateWaitOnALoopThatASwitchClosesThenSelectADroppedInner(Stream<int> firstStream)
    {
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectedCellSink = Cell.CreateSink(firstStream);
        Stream<int> fromLoopStream = MapOfALoopStream(selectedCellSink.SwitchS());
        _ = fromLoopStream.ListenOnceAsync();
        selectedCellSink.Send(secondStreamSink);
        return new WeakReference(fromLoopStream);
    }

    // The wait starts in the block of the loop, thus the set of the loop has a target before the
    // loop closes.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateWaitOnALoopStreamBeforeItsClose(Stream<int> keptStream) =>
        Stream.Loop<int>()
            .WithCaptures(l =>
                (Stream: keptStream.Snapshot(cell: l.Hold(0), f: static (n, o) => n + o),
                    Captures: l.Map(static v => v * 10).ListenOnceAsync()))
            .Captures;

    // The wait is on a merge of a map of the loop stream and a sink that nothing holds. The set of
    // the merge is a fan-out, thus a walk gives the wait to the set of the loop.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateWaitOnAMergeOfALoopStream(Stream<int> keptStream) =>
        MapOfALoopStream(keptStream).OrElse(Stream.CreateSink<int>()).ListenOnceAsync();

    // The wait is on a switch that selects a map of the loop stream. Thus, a registration gives the
    // wait to the set of the loop. Nothing holds the outer cell after the call.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateWaitOnASwitchThatSelectsALoopStream(Stream<int> keptStream) =>
        Cell.CreateSink(MapOfALoopStream(keptStream)).SwitchS().ListenOnceAsync();

    // Two running totals. A map of the stream of the inner loop feeds the outer loop. Thus, the
    // stream that closes the outer loop uses the set of the inner loop. The wait is on the outer
    // loop.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateWaitOnALoopThatASecondLoopFeeds(Stream<int> keptStream) =>
        MapOfALoopStream(MapOfALoopStream(keptStream)).ListenOnceAsync();

    // The wait is on a switch, and its registration passes the switch. The switch then selects a
    // map of a loop stream. No wait is on that loop, thus the move gives the set of the loop its
    // first target. Nothing holds the outer cell or the first inner after that.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateWaitThatASwitchMovesToALoop(Stream<int> keptStream)
    {
        CellSink<Stream<int>> selectedCellSink = Cell.CreateSink<Stream<int>>(Stream.CreateSink<int>());
        Task<int> next = selectedCellSink.SwitchS().ListenOnceAsync();
        selectedCellSink.Send(MapOfALoopStream(keptStream));
        return next;
    }

    // Two waits on one switch, thus two registrations pass it. The switch then selects a map of a
    // loop stream with no wait on it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Task<int> First, Task<int> Second) CreateTwoWaitsThatASwitchMovesToALoop(Stream<int> keptStream)
    {
        CellSink<Stream<int>> selectedCellSink = Cell.CreateSink<Stream<int>>(Stream.CreateSink<int>());
        Stream<int> switchedStream = selectedCellSink.SwitchS();

        (Task<int> First, Task<int> Second)
            waits = (switchedStream.ListenOnceAsync(), switchedStream.ListenOnceAsync());

        selectedCellSink.Send(MapOfALoopStream(keptStream));
        return waits;
    }

    // A chain of loops, each fed by a map of the stream of the loop before it. Each loop sends on
    // what it gets. The wait is on the last loop. Thus, each set in turn is the first target of
    // the set before it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<int> CreateWaitOnAChainOfLoops(Stream<int> sourceStream, int length)
    {
        Stream<int> lastStream = sourceStream;

        for (int index = 0; index < length; index++)
        {
            Stream<int> feedStream = lastStream;

            lastStream =
                Stream.Loop<int>()
                    .WithCaptures(l =>
                        (Stream: feedStream.Snapshot(cell: l.Hold(0), f: static (n, _) => n),
                            Captures: l.Map(static v => v)))
                    .Captures;
        }

        return lastStream.ListenOnceAsync();
    }

    // The stream that closes the loop is made from two sinks, thus the set of the loop goes to the
    // roots of the two. The wait on the loop fires. After that, a wait starts on a map of the
    // second sink, and nothing holds that sink or that map.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Task<int> Fired, WeakReference FromOther) CreateWaitOnTheSecondRootOfALoopThatHadAWait(
        StreamSink<int> keptStreamSink)
    {
        StreamSink<int> otherStreamSink = Stream.CreateSink<int>();
        Task<int> fired = MapOfALoopStream(keptStreamSink.OrElse(otherStreamSink)).ListenOnceAsync();
        keptStreamSink.Send(1);

        Stream<int> fromOtherStream = otherStreamSink.Map(static v => v);
        _ = fromOtherStream.ListenOnceAsync();
        return (fired, new WeakReference(fromOtherStream));
    }

    // The first wait fires and leaves the set of the loop. The second wait starts after that.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Task<int> First, Task<int> Second) CreateTwoWaitsOnALoopStreamInTurn(StreamSink<int> keptStreamSink)
    {
        Stream<int> fromLoopStream = MapOfALoopStream(keptStreamSink);
        Task<int> first = fromLoopStream.ListenOnceAsync();
        keptStreamSink.Send(1);
        return (first, fromLoopStream.ListenOnceAsync());
    }

    // A sink, and a wait that the given function starts from it. The wait holds its stream, and
    // the stream holds the sink. Nothing holds the wait or the sink after the call.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateSourceOfAWait(Func<Stream<int>, object> startWait)
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        _ = startWait(sourceStreamSink);
        return new WeakReference(sourceStreamSink);
    }

    // The set of a loop that the given stream feeds. Nothing holds the loop after the call.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateSetOfALoopWithNoWait(Stream<int> sourceStream) =>
        new(MapOfALoopStream(sourceStream).KeepListenersAlive);

    // Three switches in one loop. The first selects the output of the object, which is the second.
    // The second selects the third while inLoopCell is true. The outer of the third is a cell made
    // from the first, thus the inner of the second reaches the first. When inLoopCell is false, the
    // second selects other, which is outside the loop.
    private static SwitchLoop ThreeSwitchLoop(Stream<int> keptStream, Stream<int> otherStream, Cell<bool> inLoopCell) =>
        Transaction.Run(() =>
            ForwardReference<SwitchLoop>.WithoutCaptures(reference =>
            {
                Stream<int> firstStream = reference.Map(static l => l.Output).SwitchS();

                Cell<int> totalCell =
                    firstStream.OrElse(keptStream).Accum(initialState: 0, f: static (x, sum) => sum + x);

                Stream<int> thirdStream = totalCell.Map(_ => keptStream).SwitchS();
                Stream<int> secondStream = inLoopCell.Map(on => on ? thirdStream : otherStream).SwitchS();
                return new SwitchLoop(outputStream: secondStream, firstStream: firstStream);
            }));

    // The second switch moves out of the loop, then the wait stops. Nothing fires the first switch
    // in between, thus the wait is there when the switch moves.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateThreeSwitchLoopMoveAndCancel(
        Stream<int> keptStream,
        Stream<int> otherStream,
        CellSink<bool> inLoopCellSink)
    {
        using CancellationTokenSource cts = new();
        SwitchLoop loop = ThreeSwitchLoop(keptStream: keptStream, otherStream: otherStream, inLoopCell: inLoopCellSink);
        _ = loop.First.ListenOnceAsync(cts.Token);
        inLoopCellSink.Send(false);
        cts.Cancel();
        return new WeakReference(loop.First);
    }

    // A wait on a filter of the first switch that passes only LastValue. Also, listeners on the
    // first switch, on the second, and on a map of the second. The second switch moves out of the loop
    // and back while the listeners are in use, and then the caller drops them. The caller gets the
    // task of the wait and a weak reference to each listener, each handler, and the map.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Task<int> Wait, WeakReference[] Dropped) CreateThreeSwitchLoopWithAWaitAndListeners(
        StreamSink<int> keptStreamSink,
        StreamSink<int> otherStreamSink,
        CellSink<bool> inLoopCellSink,
        List<string> seen)
    {
        SwitchLoop loop =
            ThreeSwitchLoop(keptStream: keptStreamSink, otherStream: otherStreamSink, inLoopCell: inLoopCellSink);

        Task<int> wait = loop.First.Filter(static v => v == LastValue).ListenOnceAsync();

        Stream<int> mapStream = loop.Output.Map(static v => v + 1);
        List<WeakReference> weak = [new(mapStream)];
        List<IListener> listeners = [];

        foreach ((Stream<int> stream, string tag) in new[] { (loop.First, "first"), (loop.Output, "second"), (mapStream, "map") })
        {
            Action<int> handler = Mark<int>(seen: seen, tag: tag);
            IListener listener = stream.Listen(handler);
            weak.Add(new WeakReference(handler));
            weak.Add(new WeakReference(listener));
            listeners.Add(listener);
        }

        keptStreamSink.Send(1);
        inLoopCellSink.Send(false);
        otherStreamSink.Send(2);
        inLoopCellSink.Send(true);
        GC.KeepAlive(listeners);
        return (Wait: wait, Dropped: [.. weak]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateWaitOnALiftAndCancel(Cell<int> firstCell, Cell<int> secondCell)
    {
        using CancellationTokenSource cts = new();
        Stream<int> updatesStream = firstCell.Lift(cell2: secondCell, f: static (x, y) => x + y).Updates();
        _ = updatesStream.ListenOnceAsync(cts.Token);
        cts.Cancel();
        return new WeakReference(updatesStream);
    }

    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the list, which the one caller gives.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Map, WeakReference Lift) CreateDerivedCells(Cell<int> sourceCell, bool readTheUpdates)
    {
        Cell<int> mapCell = sourceCell.Map(static v => v + 1);
        Cell<int> liftCell = sourceCell.Lift(cell2: Cell.Constant(1), f: static (x, y) => x + y);

        if (readTheUpdates)
        {
            _ = Operational.Updates(mapCell);
            _ = Operational.Updates(liftCell);
        }

        return (Map: new WeakReference(mapCell), Lift: new WeakReference(liftCell));
    }

    // Each reset replaces the fold with a new one, which starts from a lazy sample of the fold
    // before it. The sample reads that fold directly, or through a function that holds it. The
    // switch selects the newest fold.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IListener CreateFoldsThatResetsReplace(
        Stream<int> stream,
        Stream<int> resetStream,
        bool collect,
        bool throughAFunction,
        ICollection<int> @out)
    {
        Cell<int> firstCell = Fold(stream: stream, initialState: LazySample.Defer(static () => 0), collect: collect);

        return resetStream
            .Accum(
                initialState: firstCell,
                f: (_, previousCell) => Fold(
                    stream: stream,
                    initialState: throughAFunction ? LazySample.Defer(previousCell.Sample) : previousCell.SampleLazy(),
                    collect: collect))
            .SwitchC()
            .Listen(@out.Add);
    }

    private static Cell<int> Fold(Stream<int> stream, LazySample<int> initialState, bool collect) =>
        collect
            ? stream.CollectLazy(initialState: initialState, f: static (v, state) => (v + state, v + state))
                .Hold(0)
            : stream.AccumLazy(initialState: initialState, f: static (v, state) => v + state);

    // The registry stops the links of a collected node in a sweep. The cleanup thread can also do
    // the sweep a short time after this one returns. Thus, this tries again until the count stops.
    private static async Task<int> CountLinksAfterTheSweep<T>(Node<T> node)
    {
        int count = node.GetListenersCopy().Count;

        for (int attempt = 0; attempt < 100; attempt++)
        {
            Collect();
            StreamListenerManager.Sweep();
            await Task.Delay(millisecondsDelay: 10, cancellationToken: CancellationToken.None);

            int next = node.GetListenersCopy().Count;

            if (next == count && attempt > 2)
            {
                break;
            }

            count = next;
        }

        return count;
    }

    // The map links the sink in a transaction of its own, which gives its list of links back at
    // Close.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateASinkAndAMapOfIt()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        _ = streamSink.Map(static v => v + 1);

        return new WeakReference(streamSink.Node);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Cell, IListener Listener) CreateMapAndListenToItsUpdates(
        Cell<int> sourceCell,
        ICollection<int> @out)
    {
        Cell<int> mapCell = sourceCell.Map(static v => v * 2);
        return (Cell: new WeakReference(mapCell), Listener: mapCell.Updates().Listen(@out.Add));
    }

    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the list, which every caller passes, and a call on a List<T> costs less than a call through the interface.
    private static Action<T> Mark<T>(List<string> seen, string tag) => _ => seen.Add(tag);

    // The token registration of a wait holds the listener, and the listener holds the stream. A
    // continuation on the thread pool removes the registration after the task completes or
    // cancels. Thus, the stream can stay in memory for a short time after that. This collects
    // again until the stream is gone or the time is up.
    internal static async Task<bool> IsCollectedSoon(WeakReference reference)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            Collect();

            if (!reference.IsAlive)
            {
                return true;
            }

            await Task.Delay(millisecondsDelay: 10, cancellationToken: CancellationToken.None);
        }

        return false;
    }

    // A merge that unlinked and linked again records its new links for the sweep. Thus, the sweep
    // releases those links after the collector removes the merge, and the inputs keep no dead target.
    [Test]
    public async Task TheSweepReleasesTheLinksOfAMergeThatLinkedAgain()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();

        RelinkAndDrop(firstStream: firstStreamSink, secondStream: secondStreamSink);
        Collect();
        StreamListenerManager.Sweep();

        // A collection also starts the cleanup thread. That thread can remove the dead stream from the
        // registry before the sweep above, and release it on its own thread immediately after. Thus,
        // the check waits for that release, up to a limit. A link that leaks stays, and the check then
        // fails.
        SpinWait.SpinUntil(
            condition: () =>
                firstStreamSink.Node.GetListenersCopy().Count == 0
                && secondStreamSink.Node.GetListenersCopy().Count == 0,
            timeout: TimeSpan.FromSeconds(10));

        await Assert.That(firstStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
        await Assert.That(secondStreamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RelinkAndDrop(Stream<int> firstStream, Stream<int> secondStream)
    {
        Stream<int> mergedStream = firstStream.OrElse(secondStream);
        mergedStream.Listen(static _ => { }).Dispose();

        // The unlink waits for the next transaction. The listen below then links the merge again.
        Transaction.RunVoid(static () => { });

        // The handle holds the merge, thus the two go to the collector together after this method.
        IListener heldListener = mergedStream.Listen(static _ => { });
        GC.KeepAlive(heldListener);
    }

    // The link of an input holds its action only through a weak reference. Thus, the lift of a list
    // holds the action of each input. A collection must not stop the updates of an input after the
    // first.
    [Test]
    public async Task AListLiftGetsTheUpdatesOfEachInputAfterACollection()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(2);
        CellSink<int> thirdCellSink = Cell.CreateSink(3);
        List<int> received = [];

        using IListener listener =
            ListenToAListLift(
                firstCell: firstCellSink,
                secondCell: secondCellSink,
                thirdCell: thirdCellSink,
                received: received);

        Collect();
        secondCellSink.Send(20);
        thirdCellSink.Send(30);

        await Assert.That(received).IsEquivalentTo(expected: [24, 51], ordering: CollectionOrdering.Matching);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IListener ListenToAListLift(
        Cell<int> firstCell,
        Cell<int> secondCell,
        Cell<int> thirdCell,
        ICollection<int> received)
    {
        Cell<int> sumCell =
            new[] { firstCell, secondCell, thirdCell }.Lift(static values => values[0] + values[1] + values[2]);

        return sumCell.Updates().Listen(received.Add);
    }

    // Release keeps the stopped links in the fields of the node, and each link holds its source
    // node. Thus, a live object that gets to a released node also keeps its inputs alive. A node below
    // links to its source node, but the action of that link holds the source stream. Thus, the source
    // is not released while a stream below lives. After the stream below goes, the sweep releases
    // the nodes, and no part of the graph stays alive. When the test keeps the inputs, the release
    // removes the links from the inputs, thus the inputs do not keep the released nodes.
    [Test]
    [Arguments("merge", false)]
    [Arguments("merge", true)]
    [Arguments("lift", false)]
    [Arguments("lift", true)]
    public async Task AReleasedNodeKeepsNoPartOfTheGraphAlive(string shape, bool keepTheInputs)
    {
        string[] names =
        [
            "the stream between", "the node between", "the node below", "the first input",
            "the node of the first input", "the second input", "the node of the second input"
        ];

        // The first object is the stream below, and the inputs come after it.
        (List<object> kept, WeakReference[] graph) = CreateAStreamBelowAMergeOrALift(shape);

        Collect();
        StreamListenerManager.Sweep();
        Collect();

        string[] aliveWithBelow = Alive(graph: graph, names: names);

        kept.RemoveAt(0);

        // When the test keeps the inputs, it watches only the stream between and the nodes of the
        // two streams that it dropped. The first three names are those.
        WeakReference[] watched = keepTheInputs ? [.. graph.Take(3)] : graph;

        if (!keepTheInputs)
        {
            kept.Clear();
        }

        for (int attempt = 0; attempt < 100 && watched.Any(static w => w.IsAlive); attempt++)
        {
            Collect();
            StreamListenerManager.Sweep();
            await Task.Delay(millisecondsDelay: 10, cancellationToken: CancellationToken.None);
            Collect();
        }

        string[] aliveAfter = Alive(graph: watched, names: names);

        GC.KeepAlive(kept);

        await Assert.That(aliveWithBelow)
            .IsEquivalentTo(expected: names, ordering: CollectionOrdering.Matching)
            .Because("the stream below holds the stream between, and that stream holds its inputs");

        await Assert.That(aliveAfter).IsEmpty().Because("nothing should hold a released node");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (List<object> Kept, WeakReference[] Graph) CreateAStreamBelowAMergeOrALift(string shape)
    {
        Stream<int> firstStream;
        Stream<int> secondStream;
        Stream<int> betweenStream;
        List<object> kept = [];

        if (shape == "merge")
        {
            StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
            StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
            firstStream = firstStreamSink;
            secondStream = secondStreamSink;
            betweenStream = firstStreamSink.OrElse(secondStreamSink);
            kept.AddRange([firstStreamSink, secondStreamSink]);
        }
        else
        {
            CellSink<int> firstCellSink = Cell.CreateSink(1);
            CellSink<int> secondCellSink = Cell.CreateSink(2);
            firstStream = firstCellSink.Updates();
            secondStream = secondCellSink.Updates();
            betweenStream = firstCellSink.Lift(cell2: secondCellSink, f: static (x, y) => x + y).Updates();
            kept.AddRange([firstCellSink, secondCellSink]);
        }

        Stream<int> belowStream = betweenStream.Map(static v => v + 1);

        kept.Insert(index: 0, item: belowStream);

        return (kept,
        [
            new WeakReference(betweenStream),
            new WeakReference(betweenStream.Node),
            new WeakReference(belowStream.Node),
            new WeakReference(firstStream),
            new WeakReference(firstStream.Node),
            new WeakReference(secondStream),
            new WeakReference(secondStream.Node)
        ]);
    }

    private static string[] Alive(IEnumerable<WeakReference> graph, IEnumerable<string> names) =>
        [.. graph.Zip(second: names, resultSelector: static (g, n) => g.IsAlive ? n : null).OfType<string>()];

    private static void Collect()
    {
        // Each generation, and a finalizer step in between. Stream has no finalizer. This said it
        // did, which was true at the time of writing and is not now. The finalizer that matters is
        // the sweep mechanism of StreamListenerManager, which asks for a sweep when a GC finalizes
        // it. These tests do read RegistryCount after a sweep. The generation is the other half. A
        // young collection does not see an object in a higher generation. Thus, a conclusive
        // collection has to get to all of them.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private sealed class SwitchLoop(Stream<int> outputStream, Stream<int> firstStream)
    {
        public Stream<int> Output { get; } = outputStream;

        public Stream<int> First { get; } = firstStream;
    }

    private sealed class Looped(Stream<int> outputStream, Cell<int> totalCell)
    {
        public Stream<int> Output { get; } = outputStream;

        public Cell<int> Total { get; } = totalCell;
    }
}
