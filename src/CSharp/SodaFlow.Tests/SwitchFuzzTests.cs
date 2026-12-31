using System;
using System.Collections.Generic;
using System.Linq;
using SodaFlow.Tests.Internal;
using TUnit.Core;

namespace SodaFlow.Tests;

// A seeded fuzzer for switches that can select each node of the graph. It uses only the public API.
// Each seed makes a random graph, then does random steps.
//
// The graph has these nodes:
// - cell sinks, maps, and lifts of two cells
// - SwitchC, SwitchB, SwitchS, OrElseStreams, and MergeStreams. Each switch can select each node of
//   the graph, also a switch and a node that comes after it. Thus, the links between switches
//   reverse, and rings form. Some selections are real cycles
// - switches whose outer cell comes after a chain of maps, from a sink of their own or from a node
//   of the graph. Thus, one send can change the selections of two switches, and a switch can
//   select the outer cell of a different switch
// - chains of 20 maps
// - switches that build a new map of the node that they select
// - switches whose outer cell is a sink of cells. A send builds a new cell, in its transaction if it
//   has one, and the switch selects that cell
// - one held Defer of a sink
//
// The steps are:
// - sends of values and selections, in and out of transactions
// - selections that make two switches change places
// - listeners that start and stop in and out of transactions and in handlers
// - bodies, listeners, and functions that throw
// - listeners that the caller drops for the collector. A switch with no listener disconnects
//
// After each step, the value that Sample gives for each node must agree with the model. The count
// and the last value of each listener must also agree with the model.
//
// The model computes each node from the nodes that it reads in the transaction. SwitchC and SwitchB
// read their outer cell and their new selection. SwitchS, OrElseStreams, and MergeStreams read only
// their selection from the start of the transaction. A cycle in those reads, or in the new
// selections, is a real cycle. Where a listener needs each node of the cycle, the transaction must
// throw DependencyCycleException, and each node keeps its value. A node that no listener needs can
// have no links. A cycle through that node throws only when a read or a listen needs its value.
// Thus, the fuzzer does not send a selection that makes that cycle. The Defer gives a transaction
// after the commit of the first. A cycle in that transaction makes the call throw, and the first
// transaction keeps its values.
//
// The fuzzer does not test these things:
// - the sequence of the values of a listener. It compares only the count and the last value
// - a selection whose cycle goes through a node that no listener needs, as above
// - Split, Accum, Collect, Snapshot, Gate, Once, a loop, ForwardReference, a lazy value, a timer,
//   a post, and a second thread. It builds none of them
public sealed class SwitchFuzzTests
{
    private const int FirstSeed = 1;
    private const int SeedCount = 300;

    // With the relink order from before the fix of B158, this seed makes a walk of the ranks that
    // never ends and takes memory. It is the only one of the first 4,300 seeds that does. The project
    // file limits the heap on .NET, thus the walk ends with an OutOfMemoryException there. A change of
    // the graph or of the steps gives the seed a different run. Then find a seed again with that order.
    private const int SeedOfTheEndlessWalk = 3575;
    private const int Steps = 40;

    [Test]
    public void RandomGraphsOfSwitchesAgreeWithTheModel() =>
        FuzzSupport.FailOn(RunSeeds(firstSeed: FirstSeed, count: SeedCount));

    [Test]
    public void TheSeedOfTheEndlessWalkAgreesWithTheModel() =>
        FuzzSupport.FailOn(RunSeeds(firstSeed: SeedOfTheEndlessWalk, count: 1));

    private static string RunSeeds(int firstSeed, int count) =>
        FuzzSupport.RunSeeds(
            firstSeed: firstSeed,
            count: count,
            run: static (seed, log) => new SwitchFuzz(seed: seed, log: log).Run(Steps));

    private static int F(int x, int k) => (x * 3 + k) % 97;

    private static int F2(int x, int y, int k) => (x + 2 * y + k) % 97;

    private static int Fresh(int x) => (x * 5 + 1) % 97;

    // A send to a node that takes sends. A dynamic switch reads Kind and Second. See DynamicNode.
    private enum ModelOutcome
    {
        Commits,
        Cycle,
        CycleInTheDeferredTransaction,
        CycleThroughANodeThatNoListenerNeeds
    }

    private sealed record SendItem(Node Target, int Value, int Kind, int Second)
    {
        internal void Send() => this.Target.Send(this);

        internal void Model() => this.Target.ModelSend(this);

        public override string ToString() => this.Target.DescribeSend(this);
    }

    // The outer cell of a switch: a sink of its own where Source is null, or else a node of the
    // graph and a table. Depth maps come after it.
    private sealed record Outer(Node? Source, int[] Table, int InitialPick, int Depth)
    {
        internal int[][] Lists { get; init; } = [];
    }

    private sealed class SwitchFuzz(int seed, in List<string> log)
    {
        private readonly List<string> log = log;
        private readonly Random random = new(seed);
        private readonly List<Stream<int>> updates = [];
        private readonly List<FuzzSlot> slots = [];
        private DeferNode? deferNode;

        // The nodes of the last cycle that the model found, for the log.
        private string lastCycle = string.Empty;

        // The node whose functions throw. Each function of the graph reads it. It has a value only
        // in the transaction of a step that makes a function throw.
        private Node? throwingNode;

        internal List<Node> Nodes { get; } = [];

        internal void Run(int steps)
        {
            this.Build();

            for (int step = 0; step < steps; step++)
            {
                this.Step();
                this.Check();
            }
        }

        internal void ThrowIfAsked(Node node)
        {
            if (ReferenceEquals(objA: this.throwingNode, objB: node))
            {
                throw new FuzzThrowException();
            }
        }

        // The selection of a switch of cells. A switch that builds gives a new map of the node.
        internal Cell<int> Select(Node owner, int index, bool fresh)
        {
            this.ThrowIfAsked(owner);
            Cell<int> selectedCell = this.Nodes[index].Cell;

            return fresh
                ? selectedCell.Map(v =>
                {
                    this.ThrowIfAsked(owner);

                    return Fresh(v);
                })
                : selectedCell;
        }

        // The selection of a switch of streams. Each node keeps one stream of its updates. Thus,
        // two selections of the same node give the same stream.
        internal Stream<int> SelectUpdates(Node owner, int index)
        {
            this.ThrowIfAsked(owner);

            return this.updates[index];
        }

        private void Build()
        {
            int sinkCount = this.random.Next(minValue: 2, maxValue: 4);
            int nodeCount = this.random.Next(minValue: 7, maxValue: 15);
            bool inTransaction = this.random.Next(2) == 0;
            this.log.Add($"build {nodeCount} nodes, in a transaction: {inTransaction}");

            if (inTransaction)
            {
                Transaction.RunVoid(() => this.BuildNodes(sinkCount: sinkCount, nodeCount: nodeCount));
            }
            else
            {
                this.BuildNodes(sinkCount: sinkCount, nodeCount: nodeCount);
            }

            this.log.AddRange(this.Nodes.Select(static node => $"node {node.Describe()}"));

            foreach (Node node in this.Nodes.Where(_ => this.random.Next(3) == 0))
            {
                FuzzSlot slot = this.NewSlot(node);
                slot.Listen();
                slot.Expect(node.Value);
            }

            this.log.AddRange(this.slots.Select(static slot => $"node listen {slot.Name}->{slot.Node.Name}"));
            this.Check();
        }

        private void BuildNodes(int sinkCount, int nodeCount)
        {
            for (int i = 0; i < sinkCount; i++)
            {
                this.Add(new SinkNode(name: $"n{this.Nodes.Count}", initial: this.random.Next(5)));
            }

            while (this.Nodes.Count < nodeCount)
            {
                string name = $"n{this.Nodes.Count}";
                int depth = this.random.Next(4) == 0 ? 20 : this.random.Next(3);

                // Each first selection is a node that comes before the new node. A later selection
                // can be each node of the graph.
                int earlier = this.random.Next(this.Nodes.Count);
                Outer outer = this.RandomOuter(nodeCount: nodeCount, earlier: earlier, depth: depth);

                Node node = this.random.Next(100) switch
                {
                    < 12 => new MapNode(
                        fuzz: this,
                        name: name,
                        source: this.RandomNode(),
                        k: this.Nodes.Count,
                        depth: this.random.Next(3) == 0 ? 20 : 1),
                    < 20 => new LiftNode(
                        fuzz: this,
                        name: name,
                        first: this.RandomNode(),
                        second: this.RandomNode(),
                        k: this.Nodes.Count),
                    < 40 => new CellSwitchNode(
                        fuzz: this,
                        name: name,
                        behavior: false,
                        fresh: this.random.Next(4) == 0,
                        outer: outer),
                    < 50 => new CellSwitchNode(
                        fuzz: this,
                        name: name,
                        behavior: true,
                        fresh: this.random.Next(4) == 0,
                        outer: outer),
                    < 62 => new StreamSwitchNode(fuzz: this, name: name, outer: outer),
                    < 71 => new ListNode(fuzz: this, name: name, merge: false, outer: this.ListOuter(outer)),
                    < 80 => new ListNode(fuzz: this, name: name, merge: true, outer: this.ListOuter(outer)),
                    < 92 => new DynamicNode(fuzz: this, name: name, initial: earlier),
                    _ when this.deferNode == null => this.deferNode = new DeferNode(
                        name: name,
                        source: this.Nodes.OfType<SinkNode>().First()),
                    _ => new MapNode(fuzz: this, name: name, source: this.RandomNode(), k: this.Nodes.Count, depth: 1)
                };

                this.Add(node);
            }
        }

        private void Add(Node node)
        {
            node.Index = this.Nodes.Count;
            this.Nodes.Add(node);
            this.updates.Add(node.Cell.Updates());
        }

        private Node RandomNode() => this.Nodes[this.random.Next(this.Nodes.Count)];

        // The outer cell of a switch. Half of the switches read a node of the graph, and a table
        // gives the selection for each value of that node. The entry for its value now is a node
        // that comes before the switch.
        private Outer RandomOuter(int nodeCount, int earlier, int depth)
        {
            if (this.random.Next(2) == 0)
            {
                return new Outer(Source: null, Table: [], InitialPick: earlier, Depth: depth);
            }

            Node source = this.RandomNode();
            int[] table = [.. Enumerable.Range(start: 0, count: 5).Select(_ => this.random.Next(nodeCount))];
            table[source.Value % table.Length] = earlier;

            return new Outer(Source: source, Table: table, InitialPick: earlier, Depth: depth);
        }

        // The outer cell of an OrElseStreams or a MergeStreams selects one of four lists. The first
        // list has only nodes that come before the new node.
        private Outer ListOuter(Outer outer)
        {
            int[][] lists = this.RandomLists();

            if (outer.Source is { } source)
            {
                int initialPick = source.Value % lists.Length;
                (lists[0], lists[initialPick]) = (lists[initialPick], lists[0]);

                return outer with { Table = [], InitialPick = initialPick, Lists = lists };
            }

            return outer with { InitialPick = 0, Lists = lists };
        }

        // The lists of an OrElseStreams or a MergeStreams. Each list has distinct nodes. The first
        // list has only nodes that come before the new node.
        private int[][] RandomLists()
        {
            int[][] lists = new int[4][];

            for (int i = 0; i < lists.Length; i++)
            {
                int limit = i == 0 ? this.Nodes.Count : this.Nodes.Count + 6;
                int count = this.random.Next(minValue: 1, maxValue: 4);

                lists[i] =
                [
                    .. Enumerable.Range(start: 0, count: count).Select(_ => this.random.Next(limit)).Distinct()
                ];
            }

            return lists;
        }

        private void Step()
        {
            switch (this.random.Next(100))
            {
                case < 28:
                    this.SendsInATransaction(
                        this.RandomSends(count: this.random.Next(minValue: 1, maxValue: 5), defer: true));

                    break;

                case < 42:
                    this.OneSendOutsideATransaction();

                    break;

                case < 56:
                    this.ChangePlaces();

                    break;

                case < 64:
                    this.ListenOutsideATransaction();

                    break;

                case < 70:
                    this.Stop();

                    break;

                case < 75:
                    this.DropAndCollect();

                    break;

                case < 80:
                    this.ThrowingBody();

                    break;

                case < 87:
                    this.ThrowingListener();

                    break;

                case < 95:
                    this.ThrowingFunction();

                    break;

                default:
                    this.log.Add("sample only");

                    break;
            }
        }

        // Sends to distinct nodes. The source of the Defer gets a send only where defer is true. A
        // throw in the deferred transaction comes after the commit of the first transaction.
        private List<SendItem> RandomSends(int count, bool defer)
        {
            List<Node> targets =
            [
                .. this.Nodes.Where(node =>
                    node.TakesSends && (defer || !ReferenceEquals(objA: node, objB: this.deferNode?.Source)))
            ];

            List<SendItem> sends = [];

            for (int i = 0; i < count && targets.Count > 0; i++)
            {
                Node target = targets[this.random.Next(targets.Count)];
                targets.Remove(target);

                sends.Add(
                    new SendItem(
                        Target: target,
                        Value: this.random.Next(target.SendLimit),
                        Kind: this.random.Next(3),
                        Second: this.random.Next(this.Nodes.Count)));
            }

            return sends;
        }

        // A switch that follows a second switch starts to follow a different node, and the
        // second switch starts to follow the first. The sends come in a random sequence.
        private void ChangePlaces()
        {
            List<(PickNode First, PickNode Second)> pairs =
            [
                .. this.Nodes.OfType<PickNode>()
                    .Where(static node => node is { SelectsOneNode: true, TakesSends: true })
                    .Select(node => (First: node, Second: this.Nodes[node.Pick]))
                    .Where(static pair => pair.Second is PickNode { SelectsOneNode: true, TakesSends: true })
                    .Select(static pair => (pair.First, Second: (PickNode)pair.Second))
            ];

            if (pairs.Count == 0)
            {
                this.SendsInATransaction(this.RandomSends(count: 2, defer: true));

                return;
            }

            (PickNode first, PickNode second) = pairs[this.random.Next(pairs.Count)];

            List<SendItem> sends =
            [
                new(Target: second, Value: first.Index, Kind: 0, Second: 0),
                new(Target: first, Value: this.random.Next(this.Nodes.Count), Kind: 0, Second: 0)
            ];

            if (this.random.Next(2) == 0)
            {
                sends.Reverse();
            }

            sends.AddRange(
                this.RandomSends(count: this.random.Next(2), defer: true)
                    .Where(send => send.Target != first && send.Target != second));

            this.log.Add("change places:");
            this.SendsInATransaction(sends);
        }

        private void SendsInATransaction(List<SendItem> sends)
        {
            if (this.ModelSkipsACycle(sends: sends, inTransaction: true))
            {
                return;
            }

            // Some listeners start or stop in the body, before the sends, and some in a handler. The
            // deferred transaction runs before RunVoid gives back control. A handler that does not
            // run in the first transaction can then run in the deferred transaction. Thus, a step
            // that sends to the source of the Defer has no handler that starts or stops a listener.
            bool defers = sends.Exists(send => ReferenceEquals(objA: send.Target, objB: this.deferNode?.Source));
            FuzzSlot? listenInBody = this.random.Next(5) == 0 ? this.NewSlot(this.RandomNode()) : null;
            FuzzSlot? stopInBody = this.random.Next(8) == 0 ? this.PickActiveSlot() : null;
            FuzzSlot? handlerOwner = !defers && this.random.Next(4) == 0 ? this.PickActiveSlot() : null;
            FuzzSlot? listenInHandler = null;
            FuzzSlot? stopInHandler = null;

            if (handlerOwner != null && handlerOwner != stopInBody)
            {
                if (this.random.Next(2) == 0)
                {
                    listenInHandler = this.NewSlot(this.RandomNode());
                    handlerOwner.Probe.OnFire = listenInHandler.Listen;
                }
                else
                {
                    stopInHandler = this.PickActiveSlot();

                    if (stopInHandler != null)
                    {
                        handlerOwner.Probe.OnFire = stopInHandler.Stop;
                    }
                }
            }
            else
            {
                handlerOwner = null;
            }

            this.log.Add(
                $"transaction: {Describe(sends)}; listen in body: {listenInBody?.Name}->{listenInBody?.Node.Name}; "
                + $"stop in body: {stopInBody?.Name}; in handler of {handlerOwner?.Name}: "
                + $"listen {listenInHandler?.Name}->{listenInHandler?.Node.Name}, stop {stopInHandler?.Name}");

            this.BeginModel();

            Transaction.RunVoid(() =>
            {
                listenInBody?.Listen();
                stopInBody?.Stop();
                Send(sends);
            });

            ApplySends(sends);
            this.ComputeOrFail();

            // A handler that did not run keeps its action. The model knows if it ran: its node fired.
            bool handlerRan = handlerOwner is { Node.Fired: true };
            handlerOwner?.Probe.OnFire = null;

            foreach (FuzzSlot slot in
                     this.slots.Where(s => s != listenInBody && s != listenInHandler && s != stopInBody))
            {
                if (slot == stopInHandler && handlerRan)
                {
                    // The order of the handlers in a transaction is not part of the contract. Thus,
                    // the stopped listener can get the firing of this transaction before the stop.
                    slot.AcceptZeroOrOneBeforeTheStop(fired: slot.Node.Fired, value: slot.Node.Value);

                    continue;
                }

                if (slot is { Listener: not null, Node.Fired: true })
                {
                    slot.Expect(slot.Node.Value);
                }
            }

            // A listener that starts in a transaction fires one time, with the value at the end of
            // that transaction.
            listenInBody?.Expect(listenInBody.Node.Value);

            if (listenInHandler != null)
            {
                if (handlerRan)
                {
                    listenInHandler.Expect(listenInHandler.Node.Value);
                }
                else
                {
                    this.slots.Remove(listenInHandler);
                }
            }

            this.CommitModel();
        }

        private void OneSendOutsideATransaction()
        {
            List<SendItem> sends = this.RandomSends(count: 1, defer: true);

            if (this.ModelSkipsACycle(sends: sends, inTransaction: false))
            {
                return;
            }

            this.log.Add($"send: {Describe(sends)}");
            this.BeginModel();
            Send(sends);
            ApplySends(sends);
            this.ComputeOrFail();
            this.ExpectFirings();
            this.CommitModel();
        }

        private void ListenOutsideATransaction()
        {
            FuzzSlot slot = this.NewSlot(this.RandomNode());
            this.log.Add($"listen {slot.Name}->{slot.Node.Name}");
            slot.Listen();
            slot.Expect(slot.Node.Value);
        }

        private void Stop()
        {
            FuzzSlot? slot = this.PickActiveSlot();
            this.log.Add($"stop {slot?.Name}");
            slot?.Stop();
        }

        private void DropAndCollect()
        {
            FuzzSlot? slot = this.PickActiveSlot();
            this.log.Add($"drop {slot?.Name} and collect");

            slot?.Listener = null;
            FuzzSupport.CollectGarbage();
        }

        private void ThrowingBody()
        {
            List<SendItem> sends = this.RandomSends(count: this.random.Next(minValue: 1, maxValue: 4), defer: true);
            this.log.Add($"throwing body: {Describe(sends)}");

            ExpectThrow(() =>
                Transaction.RunVoid(() =>
                {
                    Send(sends);

                    throw new FuzzThrowException();
                }));
        }

        // One listener throws. If its node fires, the transaction fails: each node keeps its value.
        // A listener that ran before the one that threw saw the firing, and the order of the
        // listeners is not part of the contract. Thus, each listener can have the firing or not.
        private void ThrowingListener()
        {
            FuzzSlot? thrower = this.PickActiveSlot();

            if (thrower == null)
            {
                this.log.Add("throwing listener: no listener");

                return;
            }

            List<SendItem> sends = this.RandomSends(count: this.random.Next(minValue: 1, maxValue: 4), defer: false);

            if (this.ModelSkipsACycle(sends: sends, inTransaction: true))
            {
                return;
            }

            this.log.Add($"throwing listener {thrower.Name}->{thrower.Node.Name}: {Describe(sends)}");
            thrower.Probe.Throw = true;
            this.BeginModel();
            ApplySends(sends);
            this.ComputeOrFail();

            try
            {
                if (thrower.Node.Fired)
                {
                    ExpectThrow(() => Transaction.RunVoid(() => Send(sends)));
                    this.AcceptAfterAThrow();
                }
                else
                {
                    Transaction.RunVoid(() => Send(sends));
                    this.ExpectFirings();
                    this.CommitModel();
                }
            }
            finally
            {
                thrower.Probe.Throw = false;
            }
        }

        // Each function of one node throws in the transaction of this step. A node that has no
        // listener runs its function only when a read needs its value. Thus, the transaction can
        // commit. Where it throws, each node keeps its value.
        private void ThrowingFunction()
        {
            Node[] withFunctions = [.. this.Nodes.Where(static node => node.HasFunctions)];
            List<SendItem> sends = this.RandomSends(count: this.random.Next(minValue: 1, maxValue: 4), defer: false);

            if (withFunctions.Length == 0 || this.Model(sends) != ModelOutcome.Commits)
            {
                this.SendsInATransaction(sends);

                return;
            }

            Node thrower = withFunctions[this.random.Next(withFunctions.Length)];
            this.log.Add($"throwing functions of {thrower.Name}: {Describe(sends)}");
            this.BeginModel();
            ApplySends(sends);
            this.ComputeOrFail();
            bool threw = false;
            this.throwingNode = thrower;

            try
            {
                Transaction.RunVoid(() => Send(sends));
            }
            catch (FuzzThrowException)
            {
                threw = true;
            }
            finally
            {
                this.throwingNode = null;
            }

            this.log.Add($"threw: {threw}");

            if (threw)
            {
                this.AcceptAfterAThrow();
            }
            else
            {
                this.ExpectFirings();
                this.CommitModel();
            }
        }

        private void AcceptAfterAThrow()
        {
            foreach (FuzzSlot slot in this.slots.Where(static s => s.Listener != null))
            {
                slot.AcceptZeroOrOne(fired: slot.Node.Fired, value: slot.Node.Value);
            }

            this.RollBackModel();
        }

        // True where the sends select a cycle. A cycle that each node of needs a listener throws.
        // The step skips a different cycle.
        private bool ModelSkipsACycle(List<SendItem> sends, bool inTransaction)
        {
            switch (this.Model(sends))
            {
                case ModelOutcome.Cycle:
                    this.CycleTransaction(sends: sends, inTransaction: inTransaction);

                    return true;

                case ModelOutcome.CycleInTheDeferredTransaction:
                    this.DeferredCycleTransaction(sends: sends, inTransaction: inTransaction);

                    return true;

                case ModelOutcome.CycleThroughANodeThatNoListenerNeeds:
                    this.log.Add(
                        $"skip a cycle through {this.lastCycle}, which a node that no listener needs is in: "
                        + Describe(sends));

                    return true;

                case ModelOutcome.Commits:
                default:
                    return false;
            }
        }

        // The model computes the sends, and the deferred transaction after them. It then goes back.
        private ModelOutcome Model(List<SendItem> sends)
        {
            object[] saved = [.. this.Nodes.Select(static node => node.Save())];
            this.BeginModel();
            HashSet<Node> needed = this.NodesThatAListenerNeeds();
            ApplySends(sends);

            ModelOutcome outcome =
                this.Classify(cycle: this.FindCycle(), needed: needed, cycleOutcome: ModelOutcome.Cycle);

            if (outcome == ModelOutcome.Commits && this.deferNode is { Source.Fired: true } defer)
            {
                int value = defer.Source.Value;
                this.Nodes.ForEach(static node => node.Commit());
                this.BeginModel();
                needed = this.NodesThatAListenerNeeds();
                defer.Deferred = value;

                outcome = this.Classify(
                    cycle: this.FindCycle(),
                    needed: needed,
                    cycleOutcome: ModelOutcome.CycleInTheDeferredTransaction);
            }

            for (int i = 0; i < this.Nodes.Count; i++)
            {
                this.Nodes[i].Restore(saved[i]);
            }

            return outcome;
        }

        private ModelOutcome Classify(List<Node>? cycle, ICollection<Node> needed, ModelOutcome cycleOutcome)
        {
            if (cycle == null)
            {
                return ModelOutcome.Commits;
            }

            this.lastCycle = string.Join(separator: " ", values: cycle.Select(static node => node.Name));

            return cycle.TrueForAll(needed.Contains) ? cycleOutcome : ModelOutcome.CycleThroughANodeThatNoListenerNeeds;
        }

        // Each node that a listener reads, through the committed selections.
        private HashSet<Node> NodesThatAListenerNeeds()
        {
            HashSet<Node> needed = [];

            Stack<Node> toVisit =
                new(this.slots.Where(static s => s.Listener != null).Select(static s => (Node)s.Node));

            while (toVisit.Count > 0)
            {
                Node node = toVisit.Pop();

                if (!needed.Add(node))
                {
                    continue;
                }

                foreach (Node input in node.Reads().Concat(node.ReadsAfter()))
                {
                    toVisit.Push(input);
                }
            }

            return needed;
        }

        // The sends select a real cycle. The transaction throws, and each node keeps its value. A
        // listener can see a firing before the throw, with a value that the model does not have.
        private void CycleTransaction(List<SendItem> sends, bool inTransaction)
        {
            this.log.Add($"cycle through {this.lastCycle}: {Describe(sends)}");

            try
            {
                if (inTransaction)
                {
                    Transaction.RunVoid(() => Send(sends));
                }
                else
                {
                    Send(sends);
                }
            }
            catch (DependencyCycleException)
            {
                foreach (FuzzSlot slot in this.slots.Where(static s => s.Listener != null))
                {
                    slot.AcceptAnyZeroOrOne();
                }

                return;
            }

            throw new FuzzMismatchException("The transaction did not throw DependencyCycleException.");
        }

        // The transaction of the sends commits. Its deferred transaction selects a real cycle, and the
        // call throws. The deferred transaction gives no value to the model. A listener can see a
        // firing in it before the throw.
        private void DeferredCycleTransaction(List<SendItem> sends, bool inTransaction)
        {
            this.log.Add($"cycle through {this.lastCycle} in the deferred transaction: {Describe(sends)}");
            this.BeginModel();
            ApplySends(sends);
            this.ComputeOrFail();

            try
            {
                if (inTransaction)
                {
                    Transaction.RunVoid(() => Send(sends));
                }
                else
                {
                    Send(sends);
                }
            }
            catch (DependencyCycleException)
            {
                this.ExpectFirings();
                this.Nodes.ForEach(static node => node.Commit());

                foreach (FuzzSlot slot in this.slots.Where(static s => s.Listener != null))
                {
                    slot.AcceptAnyZeroOrOne();
                }

                return;
            }

            throw new FuzzMismatchException("The deferred transaction did not throw DependencyCycleException.");
        }

        private static void ExpectThrow(Action action)
        {
            try
            {
                action();
            }
            catch (FuzzThrowException)
            {
                return;
            }

            throw new FuzzMismatchException("The transaction did not throw.");
        }

        private static void Send(List<SendItem> sends)
        {
            foreach (SendItem send in sends)
            {
                send.Send();
            }
        }

        private static void ApplySends(List<SendItem> sends)
        {
            foreach (SendItem send in sends)
            {
                send.Model();
            }
        }

        private static string Describe(IEnumerable<SendItem> sends) =>
            string.Join(separator: ", ", values: sends.Select(static s => s.ToString()));

        private void BeginModel()
        {
            foreach (Node node in this.Nodes)
            {
                node.Begin();
            }
        }

        private void RollBackModel()
        {
            foreach (Node node in this.Nodes)
            {
                node.RollBack();
            }
        }

        // The selections become the committed selections. A send to the source of the Defer then
        // gives one more transaction, in which only the Defer fires.
        private void CommitModel()
        {
            foreach (Node node in this.Nodes)
            {
                node.Commit();
            }

            if (this.deferNode is { Source.Fired: true } defer)
            {
                int value = defer.Source.Value;
                this.BeginModel();
                defer.Deferred = value;
                this.ComputeOrFail();
                this.ExpectFirings();

                foreach (Node node in this.Nodes)
                {
                    node.Commit();
                }
            }
        }

        private void ComputeOrFail()
        {
            if (this.FindCycle() != null)
            {
                throw new InvalidOperationException(
                    "The model found a cycle in a transaction that it expected to commit.");
            }
        }

        // Computes each node after the nodes that it reads. Gives the nodes of a real cycle, or null.
        private List<Node>? FindCycle()
        {
            int[] state = new int[this.Nodes.Count];
            List<Node> path = [];

            if (this.Nodes.Any(node =>
                    !Visit(node: node, state: state, path: path, reads: static n => n.Reads(), compute: true)))
            {
                return path;
            }

            int[] afterState = new int[this.Nodes.Count];

            return this.Nodes.Any(node =>
                !Visit(node: node, state: afterState, path: path, reads: static n => n.ReadsAfter(), compute: false))
                ? path
                : null;
        }

        // A state of 1 is a node on the path of the visit, and 2 is a node that the visit computed.
        // After a cycle, the path holds the nodes of the cycle.
        private static bool Visit(
            Node node,
            IList<int> state,
            List<Node> path,
            Func<Node, IEnumerable<Node>> reads,
            bool compute)
        {
            switch (state[node.Index])
            {
                case 1:
                    path.RemoveRange(index: 0, count: path.IndexOf(node));

                    return false;
                case 2:
                    return true;
            }

            state[node.Index] = 1;
            path.Add(node);

            if (reads(node).Any(input => !Visit(node: input, state: state, path: path, reads: reads, compute: compute)))
            {
                return false;
            }

            if (compute)
            {
                node.Compute();
            }

            path.RemoveAt(path.Count - 1);
            state[node.Index] = 2;

            return true;
        }

        private void ExpectFirings()
        {
            foreach (FuzzSlot slot in this.slots.Where(static s => s is { Listener: not null, Node.Fired: true }))
            {
                slot.Expect(slot.Node.Value);
            }
        }

        private FuzzSlot NewSlot(IFuzzNode node)
        {
            FuzzSlot slot = new(name: $"l{this.slots.Count}", node: node);
            this.slots.Add(slot);

            return slot;
        }

        private FuzzSlot? PickActiveSlot()
        {
            FuzzSlot[] active = [.. this.slots.Where(static s => s.Listener != null)];

            return active.Length == 0 ? null : active[this.random.Next(active.Length)];
        }

        private void Check()
        {
            foreach (Node node in this.Nodes)
            {
                int sampled = node.Cell.Sample();

                if (sampled != node.Value)
                {
                    throw new FuzzMismatchException(
                        $"{node.Describe()}: Sample gave {sampled}, the model has {node.Value}.");
                }
            }

            foreach (FuzzSlot slot in this.slots)
            {
                slot.Check();
            }
        }
    }

    // A node of the graph and of the model. Value is the value at the end of the transaction, and
    // Fired tells if the node fired in it.
    private abstract class Node(string name) : IFuzzNode
    {
        public string Name { get; } = name;

        internal int Index { get; set; }

        // A subclass sets the cell in its constructor.
        internal Cell<int> Cell { get => field ?? throw new InvalidOperationException("The node has no cell."); init; }

        // The value at the start of the transaction.
        internal int Old { get; private set; }

        public int Value { get; protected set; }

        public bool Fired { get; protected set; }

        internal virtual bool TakesSends => false;

        // The values that a send to this node can have.
        internal virtual int SendLimit => 0;

        internal virtual bool HasFunctions => true;

        public IListener Listen(FuzzProbe probe) => FuzzProbe.Listen(cell: this.Cell, probe: probe);

        internal virtual void Begin()
        {
            this.Old = this.Value;
            this.Fired = false;
        }

        internal virtual void RollBack()
        {
            this.Value = this.Old;
            this.Fired = false;
        }

        internal virtual void Commit()
        {
        }

        // The state of the node between transactions. Fired and Old take a value at Begin.
        internal virtual object Save() => this.Value;

        internal virtual void Restore(object state) => this.Value = (int)state;

        // The nodes that this node reads in the transaction.
        internal abstract IEnumerable<Node> Reads();

        // The nodes that this node reads after the transaction.
        internal virtual IEnumerable<Node> ReadsAfter() => this.Reads();

        internal abstract void Compute();

        internal abstract string Describe();

        internal virtual void Send(SendItem send) =>
            throw new InvalidOperationException("The node takes no send.");

        internal virtual void ModelSend(SendItem send) =>
            throw new InvalidOperationException("The node takes no send.");

        internal virtual string DescribeSend(SendItem send) => $"{this.Name}<-{send.Value}";
    }

    private sealed class SinkNode : Node
    {
        private readonly CellSink<int> valueCellSink;
        private int? sent;

        internal SinkNode(string name, int initial)
            : base(name)
        {
            this.valueCellSink = SodaFlow.Cell.CreateSink(initial);
            this.Cell = this.valueCellSink;
            this.Value = initial;
        }

        internal override bool TakesSends => true;

        internal override int SendLimit => 5;

        internal override bool HasFunctions => false;

        internal override void Begin()
        {
            base.Begin();
            this.sent = null;
        }

        internal override IEnumerable<Node> Reads() => [];

        internal override void Compute()
        {
            if (this.sent is { } value)
            {
                this.Value = value;
                this.Fired = true;
            }
        }

        internal override void Send(SendItem send) => this.valueCellSink.Send(send.Value);

        internal override void ModelSend(SendItem send) => this.sent = send.Value;

        internal override string Describe() => $"{this.Name} = sink";
    }

    // A map, or a chain of maps. The last map of a chain gives the value.
    private sealed class MapNode : Node
    {
        private readonly Node source;
        private readonly int k;
        private readonly int depth;

        internal MapNode(SwitchFuzz fuzz, string name, Node source, int k, int depth)
            : base(name)
        {
            this.source = source;
            this.k = k;
            this.depth = depth;
            Cell<int> chainCell = source.Cell;

            for (int i = 1; i < depth; i++)
            {
                chainCell = chainCell.Map(static v => v);
            }

            this.Cell = chainCell.Map(v =>
            {
                fuzz.ThrowIfAsked(this);

                return F(x: v, k: k);
            });

            this.Value = F(x: source.Value, k: k);
        }

        internal override IEnumerable<Node> Reads() => [this.source];

        internal override void Compute()
        {
            this.Value = F(x: this.source.Value, k: this.k);
            this.Fired = this.source.Fired;
        }

        internal override string Describe() =>
            $"{this.Name} = {(this.depth == 1 ? "map" : $"chain of {this.depth} maps of")} {this.source.Name}";
    }

    private sealed class LiftNode : Node
    {
        private readonly Node first;
        private readonly Node second;
        private readonly int k;

        internal LiftNode(SwitchFuzz fuzz, string name, Node first, Node second, int k)
            : base(name)
        {
            this.first = first;
            this.second = second;
            this.k = k;

            this.Cell = first.Cell.Lift(
                cell2: second.Cell,
                f: (x, y) =>
                {
                    fuzz.ThrowIfAsked(this);

                    return F2(x: x, y: y, k: k);
                });

            this.Value = F2(x: first.Value, y: second.Value, k: k);
        }

        internal override IEnumerable<Node> Reads() => [this.first, this.second];

        internal override void Compute()
        {
            this.Value = F2(x: this.first.Value, y: this.second.Value, k: this.k);
            this.Fired = this.first.Fired || this.second.Fired;
        }

        internal override string Describe() => $"{this.Name} = lift {this.first.Name} {this.second.Name}";
    }

    // A switch whose outer cell comes from a sink of ints or from a node of the graph, after a
    // chain of maps. The int selects.
    private abstract class PickNode : Node
    {
        private readonly CellSink<int>? pickCellSink;
        private readonly Outer outer;
        private int pick;
        private int? sent;

        protected PickNode(SwitchFuzz fuzz, string name, Outer outer)
            : base(name)
        {
            this.Fuzz = fuzz;
            this.outer = outer;
            this.pick = outer.InitialPick;
            Cell<int> outerCell;

            if (outer.Source is { } source)
            {
                outerCell = source.Cell;
            }
            else
            {
                this.pickCellSink = SodaFlow.Cell.CreateSink(outer.InitialPick);
                outerCell = this.pickCellSink;
            }

            for (int i = 0; i < outer.Depth; i++)
            {
                outerCell = outerCell.Map(v =>
                {
                    fuzz.ThrowIfAsked(this);

                    return v;
                });
            }

            // The selection of each value of the node.
            this.OuterCell = outer.Source == null ? outerCell : outerCell.Map(this.Decode);
        }

        // The committed selection.
        internal int Pick => this.outer.Source is { } source ? this.Decode(source.Value) : this.pick;

        // True where the selection is one node of the graph. Then two of these switches can
        // change places.
        internal virtual bool SelectsOneNode => true;

        internal override bool TakesSends => this.pickCellSink != null;

        internal override int SendLimit => this.Fuzz.Nodes.Count;

        protected SwitchFuzz Fuzz { get; }

        protected Cell<int> OuterCell { get; }

        // The selection at the start of the transaction.
        protected int StartPick => this.outer.Source is { } source ? this.Decode(source.Old) : this.pick;

        // The selection at the end of the transaction.
        protected int NewPick => this.outer.Source is { } source ? this.Decode(source.Value) : this.sent ?? this.pick;

        protected bool PickFired => this.outer.Source?.Fired ?? this.sent.HasValue;

        protected string Chain =>
            (this.outer.Source is { } source
                ? $" of {source.Name} by [{string.Join(separator: " ", values: this.outer.Table)}]"
                : string.Empty)
            + (this.outer.Depth == 0 ? string.Empty : $" after {this.outer.Depth} maps");

        // The selection for a value of the node of the outer cell. A switch of lists selects a list.
        private int Decode(int value) =>
            this.outer.Lists.Length > 0
                ? value % this.outer.Lists.Length
                : this.outer.Table[value % this.outer.Table.Length];

        // A switch of cells reads its outer cell in the transaction. A switch of streams takes its new
        // selection at the commit. Thus, its output does not read its outer cell.
        protected IEnumerable<Node> WithOuter(Func<Node> selected)
        {
            // The visit of the model computes the node of the outer cell before it reads the
            // selection. Thus, the selection comes from the new value of that node.
            if (this.outer.Source is { } source)
            {
                yield return source;
            }

            yield return selected();
        }

        internal override void Begin()
        {
            base.Begin();
            this.sent = null;
        }

        internal override void RollBack()
        {
            base.RollBack();
            this.sent = null;
        }

        internal override void Commit()
        {
            this.pick = this.NewPick;
            this.sent = null;
        }

        internal override object Save() => (this.Value, this.pick);

        internal override void Restore(object state)
        {
            (this.Value, this.pick) = ((int, int))state;
            this.sent = null;
        }

        // ReSharper disable once NullableWarningSuppressionIsUsed - Only a switch with a sink of its own takes sends.
        internal override void Send(SendItem send) => this.pickCellSink!.Send(send.Value);

        internal override void ModelSend(SendItem send) => this.sent = send.Value;
    }

    // SwitchC, or SwitchB with a hold of its updates. The switch gives the value of its new
    // selection at the end of the transaction. It fires when its outer cell fires, or when the
    // node that it selects fires.
    private sealed class CellSwitchNode : PickNode
    {
        private readonly bool behavior;
        private readonly bool fresh;

        internal CellSwitchNode(SwitchFuzz fuzz, string name, bool behavior, bool fresh, Outer outer)
            : base(fuzz: fuzz, name: name, outer: outer)
        {
            this.behavior = behavior;
            this.fresh = fresh;
            this.Value = this.ValueOf(fuzz.Nodes[outer.InitialPick]);

            this.Cell = behavior
                ? Operational.Updates(
                        this.OuterCell
                            .Map(i => fuzz.Select(owner: this, index: i, fresh: fresh).AsBehavior())
                            .SwitchB())
                    .Hold(this.Value)
                : this.OuterCell.Map(i => fuzz.Select(owner: this, index: i, fresh: fresh)).SwitchC();
        }

        internal override IEnumerable<Node> Reads() => this.WithOuter(() => this.Fuzz.Nodes[this.NewPick]);

        internal override void Compute()
        {
            Node selected = this.Fuzz.Nodes[this.NewPick];
            this.Value = this.ValueOf(selected);
            this.Fired = this.PickFired || selected.Fired;
        }

        private int ValueOf(IFuzzNode selected) => this.fresh ? Fresh(selected.Value) : selected.Value;

        internal override string Describe() =>
            $"{this.Name} = {(this.behavior ? "hold (updates (switchB" : "switchC")}"
            + $"{(this.fresh ? " of new maps" : string.Empty)}"
            + $"{(this.behavior ? "))" : string.Empty)}{this.Chain}, first {this.Fuzz.Nodes[this.Pick].Name}";
    }

    // A hold of SwitchS of the updates of the selection. SwitchS fires the stream that it selected
    // at the start of the transaction.
    private sealed class StreamSwitchNode : PickNode
    {
        internal StreamSwitchNode(SwitchFuzz fuzz, string name, Outer outer)
            : base(fuzz: fuzz, name: name, outer: outer) =>
            this.Cell = this.OuterCell.Map(i => fuzz.SelectUpdates(owner: this, index: i)).SwitchS().Hold(0);

        internal override IEnumerable<Node> Reads() => [this.Fuzz.Nodes[this.StartPick]];

        internal override IEnumerable<Node> ReadsAfter() => [this.Fuzz.Nodes[this.NewPick]];

        internal override void Compute()
        {
            Node selected = this.Fuzz.Nodes[this.StartPick];
            this.Fired = selected.Fired;
            this.Value = selected.Fired ? selected.Value : this.Old;
        }

        internal override string Describe() =>
            $"{this.Name} = hold (switchS of updates{this.Chain}), first {this.Fuzz.Nodes[this.Pick].Name}";
    }

    // A hold of OrElseStreams, or of MergeStreams with a sum, of the updates of the nodes of a
    // list. The int selects one of four lists. A new list takes effect at the commit.
    private sealed class ListNode : PickNode
    {
        private readonly bool merge;
        private readonly int[][] lists;

        internal ListNode(SwitchFuzz fuzz, string name, bool merge, Outer outer)
            : base(fuzz: fuzz, name: name, outer: outer)
        {
            this.merge = merge;
            this.lists = outer.Lists;

            this.Cell = merge
                ? this.OuterCell.Map(IReadOnlyCollection<int> (i) => this.ListOf(i))
                    .MergeStreams(j => fuzz.SelectUpdates(owner: this, index: j))
                    .Map(values =>
                    {
                        fuzz.ThrowIfAsked(this);

                        return values.Sum() % 97;
                    })
                    .Hold(0)
                : this.OuterCell.Map(IReadOnlyList<int> (i) => this.ListOf(i))
                    .OrElseStreams(j => fuzz.SelectUpdates(owner: this, index: j))
                    .Hold(0);
        }

        internal override bool SelectsOneNode => false;

        internal override int SendLimit => this.lists.Length;

        internal override IEnumerable<Node> Reads() => this.NodesOf(this.StartPick);

        internal override IEnumerable<Node> ReadsAfter() => this.NodesOf(this.NewPick);

        internal override void Compute()
        {
            Node[] fired = [.. this.NodesOf(this.StartPick).Where(static node => node.Fired)];
            this.Fired = fired.Length > 0;

            if (this.Fired)
            {
                this.Value = this.merge ? fired.Sum(static node => node.Value) % 97 : fired[0].Value;
            }
        }

        // A list can name a node that the graph does not have. That node is not in the list.
        private int[] ListOf(int pick) => [.. this.lists[pick].Where(j => j < this.Fuzz.Nodes.Count)];

        private IEnumerable<Node> NodesOf(int pick) => this.ListOf(pick).Select(j => this.Fuzz.Nodes[j]);

        internal override string DescribeSend(SendItem send) =>
            $"{this.Name}<-[{Names(this.NodesOf(send.Value))}]";

        private static string Names(IEnumerable<Node> nodes) =>
            string.Join(separator: " ", values: nodes.Select(static node => node.Name));

        internal override string Describe() =>
            $"{this.Name} = hold ({(this.merge ? "sum of mergeStreams" : "orElseStreams")}{this.Chain}), "
            + $"first [{string.Join(separator: " ", values: this.ListOf(this.Pick))}], lists "
            + string.Join(
                separator: ", ",
                values: Enumerable.Range(start: 0, count: this.lists.Length)
                    .Select(pick => $"[{string.Join(separator: " ", values: this.lists[pick])}]"));
    }

    // SwitchC of a sink of cells. A send selects a node, a new map of a node, or a new lift of two
    // nodes. The send builds the new cell, in the transaction of the send.
    private sealed class DynamicNode : Node
    {
        private readonly SwitchFuzz fuzz;
        private readonly CellSink<Cell<int>> selectionCellSink;
        private (int Kind, int First, int Second) selection;
        private (int Kind, int First, int Second)? sent;

        internal DynamicNode(SwitchFuzz fuzz, string name, int initial)
            : base(name)
        {
            this.fuzz = fuzz;
            this.selection = (Kind: 0, First: initial, Second: 0);
            this.selectionCellSink = SodaFlow.Cell.CreateSink(fuzz.Nodes[initial].Cell);
            this.Cell = this.selectionCellSink.SwitchC();
            this.Value = fuzz.Nodes[initial].Value;
        }

        internal override bool TakesSends => true;

        internal override int SendLimit => this.fuzz.Nodes.Count;

        private (int Kind, int First, int Second) NewSelection => this.sent ?? this.selection;

        internal override void Begin()
        {
            base.Begin();
            this.sent = null;
        }

        internal override void RollBack()
        {
            base.RollBack();
            this.sent = null;
        }

        internal override void Commit()
        {
            this.selection = this.NewSelection;
            this.sent = null;
        }

        internal override object Save() => (this.Value, this.selection);

        internal override void Restore(object state)
        {
            (this.Value, this.selection) = ((int, (int, int, int)))state;
            this.sent = null;
        }

        internal override IEnumerable<Node> Reads() =>
            this.NewSelection.Kind == 2
                ? [this.fuzz.Nodes[this.NewSelection.First], this.fuzz.Nodes[this.NewSelection.Second]]
                : [this.fuzz.Nodes[this.NewSelection.First]];

        internal override void Compute()
        {
            (int kind, int first, int second) = this.NewSelection;
            Node firstNode = this.fuzz.Nodes[first];
            Node secondNode = this.fuzz.Nodes[second];

            this.Value = kind switch
            {
                0 => firstNode.Value,
                1 => Fresh(firstNode.Value),
                _ => F2(x: firstNode.Value, y: secondNode.Value, k: this.Index)
            };

            this.Fired = this.sent.HasValue || firstNode.Fired || (kind == 2 && secondNode.Fired);
        }

        internal override void Send(SendItem send)
        {
            Cell<int> firstCell = this.fuzz.Nodes[send.Value].Cell;
            Cell<int> secondCell = this.fuzz.Nodes[send.Second].Cell;
            int k = this.Index;

            this.selectionCellSink.Send(
                send.Kind switch
                {
                    0 => firstCell,
                    1 => firstCell.Map(v =>
                    {
                        this.fuzz.ThrowIfAsked(this);

                        return Fresh(v);
                    }),
                    _ => firstCell.Lift(
                        cell2: secondCell,
                        f: (x, y) =>
                        {
                            this.fuzz.ThrowIfAsked(this);

                            return F2(x: x, y: y, k: k);
                        })
                });
        }

        internal override void ModelSend(SendItem send) => this.sent = (send.Kind, send.Value, send.Second);

        internal override string DescribeSend(SendItem send) =>
            send.Kind switch
            {
                0 => $"{this.Name}<-{this.fuzz.Nodes[send.Value].Name}",
                1 => $"{this.Name}<-new map {this.fuzz.Nodes[send.Value].Name}",
                _ => $"{this.Name}<-new lift {this.fuzz.Nodes[send.Value].Name} {this.fuzz.Nodes[send.Second].Name}"
            };

        internal override string Describe() =>
            $"{this.Name} = switchC of a sink of cells, first {this.fuzz.Nodes[this.selection.First].Name}";
    }

    // A hold of Defer of the updates of a sink. It fires in a transaction of its own, after the
    // commit of the transaction of the send.
    private sealed class DeferNode : Node
    {
        internal DeferNode(string name, SinkNode source)
            : base(name)
        {
            this.Source = source;
            this.Cell = Operational.Defer(source.Cell.Updates()).Hold(0);
        }

        internal SinkNode Source { get; }

        // The value of the deferred transaction, or null in a transaction of a step.
        internal int? Deferred { get; set; }

        internal override bool HasFunctions => false;

        internal override void Begin()
        {
            base.Begin();
            this.Deferred = null;
        }

        internal override IEnumerable<Node> Reads() => [];

        internal override void Compute()
        {
            if (this.Deferred is { } value)
            {
                this.Value = value;
                this.Fired = true;
            }
        }

        internal override string Describe() => $"{this.Name} = hold (defer (updates {this.Source.Name}))";
    }
}
