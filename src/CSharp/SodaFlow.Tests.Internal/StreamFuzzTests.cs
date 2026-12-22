using System;
using System.Collections.Generic;
using System.Linq;
using SodaFlow.Functional;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

// A seeded fuzzer for streams. Each seed makes a random graph, then does random steps.
//
// The graph has these nodes:
// - stream sinks and cell sinks
// - maps, filters, merges with a function, OrElse of a list, and merges into optional values
// - snapshots, SnapshotLatest, gates, holds, accums, Calm, and SwitchS
// - in a second test, pairs of switches that can follow each other: two SwitchS, or a SwitchS and
//   a SwitchC. A selection of a real cycle throws DependencyCycleException.
//
// The steps are:
// - sends in and out of transactions
// - listeners that start and stop in and out of transactions and in handlers
// - bodies and listeners that throw
// - listeners that the caller drops for the collector
//
// In each transaction, each listener must get the firing that the model gives. If the model gives
// no firing, the listener must get none. The value that Sample gives for each cell must also agree
// with the model.
//
// The model computes the nodes in the order of construction, because each node reads only nodes
// made before it. A stream node has a value only in a transaction where it fires. A cell node keeps
// its value at the start of the transaction and at its end.
public sealed class StreamFuzzTests
{
    private const int FirstSeed = 1;
    private const int SeedCount = 500;
    private const int Steps = 60;

    [Test]
    public void RandomStreamGraphsAgreeWithTheModel()
    {
        string failures =
            FuzzSupport.RunSeeds(
                firstSeed: FirstSeed,
                count: SeedCount,
                run: static (seed, log) => new StreamFuzz(seed: seed, log: log, withPairs: false).Run(Steps));

        FuzzSupport.FailOn(failures);
    }

    // The same, with pairs of switches. See SwitchPairNode. A test of its own keeps the graph of each
    // seed of the test above, and thus also the case of seed 441.
    [Test]
    public void RandomStreamGraphsWithPairsOfSwitchesAgreeWithTheModel()
    {
        string failures =
            FuzzSupport.RunSeeds(
                firstSeed: FirstSeed,
                count: SeedCount,
                run: static (seed, log) => new StreamFuzz(seed: seed, log: log, withPairs: true).Run(Steps));

        FuzzSupport.FailOn(failures);
    }

    // A Snapshot that reads the value at the end of the transaction fails this seed at step 9. There,
    // a handler starts a listener on a snapshot, and the snapshot then fires late in the transaction.
    // The test names this seed, thus a smaller SeedCount keeps it. A change to the fuzzer changes the
    // graph of each seed. After such a change, make sure that this seed still makes that case.
    // StreamTests in SodaFlow.Tests has a plain test of the same case.
    [Test]
    public void Seed441StartsAListenerOnASnapshotLateInATransaction()
    {
        string failures =
            FuzzSupport.RunSeeds(
                firstSeed: 441,
                count: 1,
                run: static (seed, log) => new StreamFuzz(seed: seed, log: log, withPairs: false).Run(Steps));

        FuzzSupport.FailOn(failures);
    }

    private sealed class StreamFuzz(int seed, in List<string> log, bool withPairs)
    {
        private readonly List<string> log = log;

        // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed
        // so withPairs is not captured.
        private readonly bool withPairs = withPairs;

        private readonly List<SwitchPairNode> pairs = [];
        private readonly Random random = new(seed);
        private readonly List<Node> nodes = [];
        private readonly List<StreamNode> streams = [];
        private readonly List<CellNode> cells = [];
        private readonly List<StreamSinkNode> streamSinks = [];
        private readonly List<CellSinkNode> cellSinks = [];
        private readonly List<FuzzSlot> slots = [];

        internal void Run(int steps)
        {
            this.Build();

            for (int step = 0; step < steps; step++)
            {
                this.Step();
                this.Check();
            }
        }

        private void Build()
        {
            int count = this.random.Next(minValue: 8, maxValue: 24);
            bool inTransaction = this.random.Next(2) == 0;
            this.log.Add($"build {count} nodes, in a transaction: {inTransaction}");

            if (inTransaction)
            {
                Transaction.RunVoid(() => this.BuildNodes(count));
            }
            else
            {
                this.BuildNodes(count);
            }

            this.log.AddRange(this.nodes.Select(static node => $"node {node.Describe()}"));
            this.log.AddRange(this.slots.Select(static slot => $"node listen {slot.Name}->{slot.Node.Name}"));
            this.Check();
        }

        private void BuildNodes(int count)
        {
            this.Add(new StreamSinkNode("s0"));
            this.Add(new StreamSinkNode("s1"));
            this.Add(new CellSinkNode(name: "c2", initial: this.random.Next(5)));

            while (this.nodes.Count < count)
            {
                string name = $"n{this.nodes.Count}";

                if (this.withPairs && this.random.Next(8) == 0)
                {
                    this.AddSwitchPair(name: name, secondName: $"n{this.nodes.Count + 1}");

                    continue;
                }

                Node node =
                    this.random.Next(16) switch
                    {
                        0 => new StreamSinkNode(name),
                        1 => new CellSinkNode(name: name, initial: this.random.Next(5)),
                        2 => new MapNode(name: name, source: this.PickStream(), k: this.random.Next(7)),
                        3 => new FilterNode(name: name, source: this.PickStream()),
                        4 => new MergeNode(name: name, a: this.PickStream(), b: this.PickStream()),
                        5 => new OrElseNode(
                            name: name,
                            inputs:
                            [
                                .. Enumerable.Range(start: 0, count: this.random.Next(minValue: 1, maxValue: 4))
                                    .Select(_ => this.PickStream())
                            ]),
                        6 => new MergeOptionalNode(name: name, a: this.PickStream(), b: this.PickStream()),
                        7 => new SnapshotNode(name: name, source: this.PickStream(), cell: this.PickCell(), latest: false),
                        8 => new SnapshotNode(name: name, source: this.PickStream(), cell: this.PickCell(), latest: true),
                        9 => new GateNode(name: name, source: this.PickStream(), cell: this.PickCell()),
                        10 => new HoldNode(name: name, source: this.PickStream(), initial: this.random.Next(5)),
                        11 => new AccumNode(name: name, source: this.PickStream(), initial: this.random.Next(5)),
                        12 => new CalmNode(name: name, source: this.PickStream()),
                        13 => new SwitchSNode(
                            name: name,
                            selector: this.PickCell(),
                            candidates:
                            [
                                .. Enumerable.Range(start: 0, count: this.random.Next(minValue: 1, maxValue: 4))
                                    .Select(_ => this.PickStream())
                            ]),
                        14 => new UpdatesNode(name: name, cell: this.PickCell()),
                        _ => new MapNode(name: name, source: this.PickStream(), k: this.random.Next(7))
                    };

                this.Add(node);
            }

            int listeners = this.random.Next(minValue: 1, maxValue: 6);

            for (int i = 0; i < listeners; i++)
            {
                FuzzSlot slot = this.NewSlot(this.PickListenable());
                slot.Listen();

                if (slot.Node is CellNode cell)
                {
                    slot.Expect(cell.Value);
                }
            }
        }

        // A pair whose selector selects a real cycle is not made.
        private void AddSwitchPair(string name, string secondName)
        {
            CellNode selector = this.PickCell();

            if (SwitchPairNode.Mask(selector.Value) == 0)
            {
                return;
            }

            SwitchPairNode pair =
                this.random.Next(2) == 0
                    ? new SwitchSPairNode(
                        name: name,
                        secondName: secondName,
                        selector: selector,
                        firstUser: this.PickStream(),
                        secondUser: this.PickStream())
                    : new SwitchSAndSwitchCNode(
                        name: name,
                        secondName: secondName,
                        selector: selector,
                        streamUser: this.PickStream(),
                        cellUser: this.PickCell(),
                        initial: this.random.Next(5));

            this.pairs.Add(pair);
            this.Add(pair);
            this.Add(pair.Second);
        }

        private void Add(Node node)
        {
            this.nodes.Add(node);

            switch (node)
            {
                case StreamNode stream:
                    this.streams.Add(stream);

                    if (stream is StreamSinkNode sink)
                    {
                        this.streamSinks.Add(sink);
                    }

                    break;

                case CellNode cell:
                    this.cells.Add(cell);

                    if (cell is CellSinkNode cellSink)
                    {
                        this.cellSinks.Add(cellSink);
                    }

                    break;
            }
        }

        private StreamNode PickStream() => this.streams[this.random.Next(this.streams.Count)];

        private CellNode PickCell() => this.cells[this.random.Next(this.cells.Count)];

        // Most listeners are on streams. A few are on cells, which fire their value when they start.
        private Node PickListenable() => this.random.Next(5) == 0 ? this.PickCell() : this.PickStream();

        private FuzzSlot NewSlot(IFuzzNode node)
        {
            FuzzSlot slot = new(name: $"l{this.slots.Count}", node: node);
            this.slots.Add(slot);

            return slot;
        }

        private FuzzSlot? PickActiveSlot()
        {
            List<FuzzSlot> active = [.. this.slots.Where(static s => s.Listener != null)];

            return active.Count == 0 ? null : active[this.random.Next(active.Count)];
        }

        private void Step()
        {
            switch (this.random.Next(100))
            {
                case < 35:
                    this.SendsInATransaction();

                    break;

                case < 55:
                    this.OneSendOutsideATransaction();

                    break;

                case < 65:
                    this.ListenOutsideATransaction();

                    break;

                case < 73:
                    this.Stop();

                    break;

                case < 79:
                    this.DropAndCollect();

                    break;

                case < 86:
                    this.ThrowingBody();

                    break;

                case < 94:
                    this.ThrowingListener();

                    break;

                default:
                    this.log.Add("sample only");

                    break;
            }
        }

        // A list of sends. A stream sink adds the values that it gets, as its coalesce function
        // does. A cell sink takes the last value that it gets.
        private List<(Node Sink, int Value)> RandomSends(int count)
        {
            List<(Node, int)> sends = [];

            for (int i = 0; i < count; i++)
            {
                sends.Add(
                    this.random.Next(4) == 0
                        ? (this.cellSinks[this.random.Next(this.cellSinks.Count)], this.random.Next(5))
                        : (this.streamSinks[this.random.Next(this.streamSinks.Count)], this.random.Next(minValue: 1, maxValue: 6)));
            }

            return sends;
        }

        private static void Send(List<(Node Sink, int Value)> sends)
        {
            foreach ((Node sink, int value) in sends)
            {
                if (sink is StreamSinkNode stream)
                {
                    stream.Sink.Send(value);
                }
                else
                {
                    ((CellSinkNode)sink).Sink.Send(value);
                }
            }
        }

        private static void ApplySends(List<(Node Sink, int Value)> sends)
        {
            foreach ((Node sink, int value) in sends)
            {
                if (sink is StreamSinkNode stream)
                {
                    stream.Add(value);
                }
                else
                {
                    ((CellSinkNode)sink).Sent = value;
                }
            }
        }

        private static string Describe(IEnumerable<(Node Sink, int Value)> sends) =>
            string.Join(separator: ", ", values: sends.Select(static s => $"{s.Sink.Name}<-{s.Value}"));

        private void SendsInATransaction()
        {
            List<(Node Sink, int Value)> sends = this.RandomSends(this.random.Next(minValue: 1, maxValue: 5));

            if (this.SelectsACycle(sends))
            {
                this.CycleTransaction(sends);

                return;
            }

            // Some listeners start or stop in the body, before the sends, and some in a handler.
            FuzzSlot? listenInBody = this.random.Next(5) == 0 ? this.NewSlot(this.PickListenable()) : null;
            FuzzSlot? stopInBody = this.random.Next(8) == 0 ? this.PickActiveSlot() : null;
            FuzzSlot? handlerOwner = this.random.Next(5) == 0 ? this.PickActiveSlot() : null;
            FuzzSlot? listenInHandler = null;
            FuzzSlot? stopInHandler = null;

            if (handlerOwner != null && handlerOwner != stopInBody)
            {
                if (this.random.Next(2) == 0)
                {
                    listenInHandler = this.NewSlot(this.PickListenable());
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
            this.ComputeModel();

            bool handlerRan = handlerOwner is { Node.Fired: true };
            handlerOwner?.Probe.OnFire = null;

            foreach (FuzzSlot slot in this.slots.Where(s => s != listenInBody && s != listenInHandler && s != stopInBody))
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

            // A listener that starts in a transaction gets the firing of that transaction. A
            // listener on a cell gets one firing, with the value at the end of the transaction.
            ExpectNewListener(listenInBody);

            if (listenInHandler != null)
            {
                if (handlerRan)
                {
                    ExpectNewListener(listenInHandler);
                }
                else
                {
                    this.slots.Remove(listenInHandler);
                }
            }
        }

        private static void ExpectNewListener(FuzzSlot? slot)
        {
            if (slot != null && (slot.Node is CellNode || slot.Node.Fired))
            {
                slot.Expect(slot.Node.Value);
            }
        }

        private void OneSendOutsideATransaction()
        {
            List<(Node Sink, int Value)> sends = this.RandomSends(1);

            if (this.SelectsACycle(sends))
            {
                this.CycleTransaction(sends);

                return;
            }

            this.log.Add($"send: {Describe(sends)}");
            this.BeginModel();
            Send(sends);
            ApplySends(sends);
            this.ComputeModel();
            this.ExpectFirings();
        }

        private void ListenOutsideATransaction()
        {
            FuzzSlot slot = this.NewSlot(this.PickListenable());
            this.log.Add($"listen {slot.Name}->{slot.Node.Name}");
            slot.Listen();

            if (slot.Node is CellNode cell)
            {
                slot.Expect(cell.Value);
            }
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
            List<(Node Sink, int Value)> sends = this.RandomSends(this.random.Next(minValue: 1, maxValue: 4));
            this.log.Add($"throwing body: {Describe(sends)}");

            ExpectThrow(() =>
                Transaction.RunVoid(() =>
                {
                    Send(sends);

                    throw new FuzzThrowException();
                }));
        }

        // One listener throws. If its node fires, the transaction fails: each cell keeps its
        // value. A listener that ran before the one that threw saw the firing, and the order of the
        // listeners is not part of the contract. Thus, each listener can have the firing or not.
        private void ThrowingListener()
        {
            FuzzSlot? thrower = this.PickActiveSlot();

            if (thrower == null)
            {
                this.log.Add("throwing listener: no listener");

                return;
            }

            List<(Node Sink, int Value)> sends = this.RandomSends(this.random.Next(minValue: 1, maxValue: 4));

            if (this.SelectsACycle(sends))
            {
                this.CycleTransaction(sends);

                return;
            }

            this.log.Add($"throwing listener {thrower.Name}->{thrower.Node.Name}: {Describe(sends)}");
            thrower.Probe.Throw = true;
            this.BeginModel();
            ApplySends(sends);
            this.ComputeModel();

            try
            {
                if (thrower.Node.Fired)
                {
                    ExpectThrow(() => Transaction.RunVoid(() => Send(sends)));

                    foreach (FuzzSlot slot in this.slots.Where(static s => s.Listener != null))
                    {
                        slot.AcceptZeroOrOne(fired: slot.Node.Fired, value: slot.Node.Value);
                    }

                    this.RollBackModel();
                }
                else
                {
                    Transaction.RunVoid(() => Send(sends));
                    this.ExpectFirings();
                }
            }
            finally
            {
                thrower.Probe.Throw = false;
            }
        }

        // The model computes the sends, and then goes back. True when a pair selects a real cycle.
        private bool SelectsACycle(List<(Node Sink, int Value)> sends)
        {
            if (this.pairs.Count == 0)
            {
                return false;
            }

            this.BeginModel();
            ApplySends(sends);
            this.ComputeModel();
            bool cycle = this.pairs.Any(static pair => pair.SelectsACycle);
            this.RollBackModel();

            return cycle;
        }

        // A pair selects a real cycle. The transaction throws, and each cell keeps its value. A
        // listener can see a firing before the throw, with a value that the model does not have.
        private void CycleTransaction(List<(Node Sink, int Value)> sends)
        {
            this.log.Add($"cycle: {Describe(sends)}");

            try
            {
                Transaction.RunVoid(() => Send(sends));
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

        private void BeginModel()
        {
            foreach (Node node in this.nodes)
            {
                node.Begin();
            }
        }

        private void ComputeModel()
        {
            foreach (Node node in this.nodes)
            {
                node.Compute();
            }
        }

        private void RollBackModel()
        {
            foreach (Node node in this.nodes)
            {
                node.RollBack();
            }
        }

        private void ExpectFirings()
        {
            foreach (FuzzSlot slot in this.slots.Where(static s => s is { Listener: not null, Node.Fired: true }))
            {
                slot.Expect(slot.Node.Value);
            }
        }

        private void Check()
        {
            foreach (CellNode cell in this.cells)
            {
                int sampled = cell.Cell.Sample();

                if (sampled != cell.Value)
                {
                    throw new FuzzMismatchException($"{cell.Describe()}: Sample gave {sampled}, the model has {cell.Value}.");
                }
            }

            foreach (FuzzSlot slot in this.slots)
            {
                slot.Check();
            }
        }
    }

    private abstract class Node(string name) : IFuzzNode
    {
        public string Name { get; } = name;

        public bool Fired { get; protected set; }

        public int Value { get; protected set; }

        public abstract IListener Listen(FuzzProbe probe);

        internal abstract void Begin();

        internal abstract void Compute();

        internal abstract void RollBack();

        internal abstract string Describe();
    }

    private abstract class StreamNode(string name) : Node(name)
    {
        // A subclass sets the stream in its constructor.
        internal Stream<int> Stream { get => field ?? throw new InvalidOperationException("The node has no stream."); init; }

        public override IListener Listen(FuzzProbe probe) => FuzzProbe.Listen(stream: this.Stream, probe: probe);

        internal override void Begin()
        {
            this.Fired = false;
            this.Value = 0;
        }

        // This does not call Begin, because a node that keeps a state overrides Begin to keep the
        // state at the start of the transaction.
        internal override void RollBack()
        {
            this.Fired = false;
            this.Value = 0;
        }

        protected void Fire(int value)
        {
            this.Fired = true;
            this.Value = value;
        }
    }

    private abstract class CellNode(string name) : Node(name)
    {
        // A subclass sets the cell in its constructor.
        internal Cell<int> Cell { get => field ?? throw new InvalidOperationException("The node has no cell."); init; }

        // The value at the start of the transaction.
        internal int Old { get; private set; }

        public override IListener Listen(FuzzProbe probe) => FuzzProbe.Listen(cell: this.Cell, probe: probe);

        internal override void Begin()
        {
            this.Old = this.Value;
            this.Fired = false;
        }

        internal override void RollBack()
        {
            this.Value = this.Old;
            this.Fired = false;
        }

        protected void Set(bool fired, int value)
        {
            this.Fired = fired;
            this.Value = value;
        }

        protected void Init(int value) => this.Value = value;
    }

    private sealed class StreamSinkNode : StreamNode
    {
        internal StreamSinkNode(string name)
            : base(name)
        {
            this.Sink = SodaFlow.Stream.CreateSink<int>(static (a, b) => a + b);
            this.Stream = this.Sink;
        }

        internal StreamSink<int> Sink { get; }

        private int? pending;

        internal void Add(int value) => this.pending = this.pending + value ?? value;

        internal override void Compute()
        {
            if (this.pending.HasValue)
            {
                this.Fire(this.pending.Value);
            }

            this.pending = null;
        }

        internal override void RollBack()
        {
            base.RollBack();
            this.pending = null;
        }

        internal override string Describe() => $"{this.Name} = stream sink";
    }

    private sealed class CellSinkNode : CellNode
    {
        internal CellSinkNode(string name, int initial)
            : base(name)
        {
            this.Sink = SodaFlow.Cell.CreateSink(initial);
            this.Cell = this.Sink;
            this.Init(initial);
        }

        internal CellSink<int> Sink { get; }

        internal int? Sent { get; set; }

        internal override void Compute()
        {
            this.Set(fired: this.Sent.HasValue, value: this.Sent ?? this.Old);
            this.Sent = null;
        }

        internal override void RollBack()
        {
            base.RollBack();
            this.Sent = null;
        }

        internal override string Describe() => $"{this.Name} = cell sink";
    }

    private sealed class MapNode : StreamNode
    {
        private readonly StreamNode source;
        private readonly int k;

        internal MapNode(string name, StreamNode source, int k)
            : base(name)
        {
            this.source = source;
            this.k = k;
            this.Stream = source.Stream.Map(x => F(x: x, k: k));
        }

        private static int F(int x, int k) => (x * 3 + k) % 7;

        internal override void Compute()
        {
            if (this.source.Fired)
            {
                this.Fire(F(x: this.source.Value, k: this.k));
            }
        }

        internal override string Describe() => $"{this.Name} = map {this.source.Name} (k {this.k})";
    }

    private sealed class FilterNode : StreamNode
    {
        private readonly StreamNode source;

        internal FilterNode(string name, StreamNode source)
            : base(name)
        {
            this.source = source;
            this.Stream = source.Stream.Filter(static x => x % 2 == 0);
        }

        internal override void Compute()
        {
            if (this.source.Fired && this.source.Value % 2 == 0)
            {
                this.Fire(this.source.Value);
            }
        }

        internal override string Describe() => $"{this.Name} = filter {this.source.Name}";
    }

    // Merge with a function: when the two fire in one transaction, the function gets the value of
    // the first, then the value of the second.
    private sealed class MergeNode : StreamNode
    {
        private readonly StreamNode a;
        private readonly StreamNode b;

        internal MergeNode(string name, StreamNode a, StreamNode b)
            : base(name)
        {
            this.a = a;
            this.b = b;
            this.Stream = a.Stream.Merge(stream2: b.Stream, f: F);
        }

        private static int F(int x, int y) => (x * 2 + y) % 11;

        internal override void Compute()
        {
            switch (this.a.Fired, this.b.Fired)
            {
                case (true, true):
                    this.Fire(F(x: this.a.Value, y: this.b.Value));

                    break;

                case (true, _):
                    this.Fire(this.a.Value);

                    break;

                case (_, true):
                    this.Fire(this.b.Value);

                    break;
            }
        }

        internal override string Describe() => $"{this.Name} = merge {this.a.Name} {this.b.Name}";
    }

    // OrElse of a list: the first input in the list that fires wins.
    private sealed class OrElseNode : StreamNode
    {
        private readonly List<StreamNode> inputs;

        internal OrElseNode(string name, List<StreamNode> inputs)
            : base(name)
        {
            this.inputs = inputs;
            this.Stream = inputs.Select(static n => n.Stream).ToList().OrElse();
        }

        internal override void Compute()
        {
            StreamNode? first = this.inputs.FirstOrDefault(static n => n.Fired);

            if (first != null)
            {
                this.Fire(first.Value);
            }
        }

        internal override string Describe() =>
            $"{this.Name} = orElse {string.Join(separator: " ", values: this.inputs.Select(static n => n.Name))}";
    }

    // A merge into optional values fires when one or the two inputs fire, with no value for an
    // input that did not fire. The map writes the pair as one number, with 9 for no value.
    private sealed class MergeOptionalNode : StreamNode
    {
        private readonly StreamNode a;
        private readonly StreamNode b;

        internal MergeOptionalNode(string name, StreamNode a, StreamNode b)
            : base(name)
        {
            this.a = a;
            this.b = b;
            this.Stream = a.Stream.Merge(b.Stream).Map(static t => t.Item1.ValueOr(9) * 100 + t.Item2.ValueOr(9));
        }

        internal override void Compute()
        {
            if (this.a.Fired || this.b.Fired)
            {
                this.Fire((this.a.Fired ? this.a.Value : 9) * 100 + (this.b.Fired ? this.b.Value : 9));
            }
        }

        internal override string Describe() => $"{this.Name} = merge optional {this.a.Name} {this.b.Name}";
    }

    // A snapshot reads the value of the cell at the start of the transaction. SnapshotLatest reads
    // the value at the end of the transaction.
    private sealed class SnapshotNode : StreamNode
    {
        private readonly StreamNode source;
        private readonly CellNode cell;
        private readonly bool latest;

        internal SnapshotNode(string name, StreamNode source, CellNode cell, bool latest)
            : base(name)
        {
            this.source = source;
            this.cell = cell;
            this.latest = latest;
            this.Stream = latest ? source.Stream.SnapshotLatest(cell: cell.Cell, f: F) : source.Stream.Snapshot(cell: cell.Cell, f: F);
        }

        private static int F(int s, int c) => s * 10 + c;

        internal override void Compute()
        {
            if (this.source.Fired)
            {
                this.Fire(F(s: this.source.Value, c: this.latest ? this.cell.Value : this.cell.Old));
            }
        }

        internal override string Describe() =>
            $"{this.Name} = {(this.latest ? "snapshotLatest" : "snapshot")} {this.source.Name} {this.cell.Name}";
    }

    // A gate reads its cell at the start of the transaction, as a snapshot does.
    private sealed class GateNode : StreamNode
    {
        private readonly StreamNode source;
        private readonly CellNode cell;

        internal GateNode(string name, StreamNode source, CellNode cell)
            : base(name)
        {
            this.source = source;
            this.cell = cell;
            this.Stream = source.Stream.Gate(cell.Cell.Map(static x => x % 2 == 0));
        }

        internal override void Compute()
        {
            if (this.source.Fired && this.cell.Old % 2 == 0)
            {
                this.Fire(this.source.Value);
            }
        }

        internal override string Describe() => $"{this.Name} = gate {this.source.Name} by {this.cell.Name}";
    }

    // Calm fires a value only if it is not the value that Calm fired last.
    private sealed class CalmNode : StreamNode
    {
        private readonly StreamNode source;
        private int? lastFired;
        private int? lastFiredAtStart;

        internal CalmNode(string name, StreamNode source)
            : base(name)
        {
            this.source = source;
            this.Stream = source.Stream.Calm();
        }

        internal override void Begin()
        {
            base.Begin();
            this.lastFiredAtStart = this.lastFired;
        }

        internal override void Compute()
        {
            if (this.source.Fired && this.source.Value != this.lastFired)
            {
                this.Fire(this.source.Value);
                this.lastFired = this.source.Value;
            }
        }

        internal override void RollBack()
        {
            base.RollBack();
            this.lastFired = this.lastFiredAtStart;
        }

        internal override string Describe() => $"{this.Name} = calm {this.source.Name}";
    }

    // SwitchS fires the stream that the selector held at the start of the transaction.
    private sealed class SwitchSNode : StreamNode
    {
        private readonly CellNode selector;
        private readonly List<StreamNode> candidates;

        internal SwitchSNode(string name, CellNode selector, List<StreamNode> candidates)
            : base(name)
        {
            this.selector = selector;
            this.candidates = candidates;
            Stream<int>[] inner = [.. candidates.Select(static n => n.Stream)];
            this.Stream = selector.Cell.Map(i => inner[i % inner.Length]).SwitchS();
        }

        internal override void Compute()
        {
            StreamNode current = this.candidates[this.selector.Old % this.candidates.Count];

            if (current.Fired)
            {
                this.Fire(current.Value);
            }
        }

        internal override string Describe() =>
            $"{this.Name} = switchS by {this.selector.Name} of {string.Join(separator: " ", values: this.candidates.Select(static n => n.Name))}";
    }

    // Two switches that can follow each other. Bit 0 of the mask that the selector gives chooses the
    // user of the first switch, and bit 1 the user of the second. A switch that does not follow its
    // user follows the other switch. Mask 0 selects a real cycle. This node is the first switch,
    // which is a switch of streams. It computes the second.
    private abstract class SwitchPairNode(string name) : StreamNode(name)
    {
        // ReSharper disable once CollectionNeverQueried.Local - The list keeps the listeners alive.
        protected readonly List<IListener> KeepListeners = [];

        internal abstract Node Second { get; }

        internal bool SelectsACycle { get; set; }

        // The updates of a switch of cells fire two times in a transaction where the outer cell fires
        // and the previous cell also fires. The model gives one firing, with the value at the end. A
        // merge gives one firing with its last value. Remove this when the switch fires one time.
        internal static Stream<int> OneFiring(Stream<int> updatesStream) =>
            updatesStream.Merge(stream2: SodaFlow.Stream.Never<int>(), f: static (_, last) => last);

        internal static int Mask(int selected)
        {
            int[] masks = [1, 2, 3, 0, 2, 1];

            return masks[(selected % masks.Length + masks.Length) % masks.Length];
        }
    }

    // Two switches of streams. A switch that follows the other adds 1. A switch of streams fires from
    // the stream that it selected at the start of the transaction. Thus, the old mask gives the
    // firings, and only a new mask of 0 throws.
    private sealed class SwitchSPairNode : SwitchPairNode
    {
        private readonly CellNode selector;
        private readonly StreamNode firstUser;
        private readonly StreamNode secondUser;
        private readonly PairStreamNode second;

        internal SwitchSPairNode(string name, string secondName, CellNode selector, StreamNode firstUser, StreamNode secondUser)
            : base(name)
        {
            this.selector = selector;
            this.firstUser = firstUser;
            this.secondUser = secondUser;
            Cell<int> selectorCell = selector.Cell;
            Stream<int> firstUserStream = firstUser.Stream;
            Stream<int> secondUserStream = secondUser.Stream;

            // SF1002 reports a cycle here. The pair has a cycle only for a mask of 0.
#pragma warning disable SF1002 // The analyzer does not follow the selections of a switch.
            (Stream<int> secondStream, Stream<int> firstStream) = SodaFlow.Stream.Loop<int>()
                .WithCaptures(secondLoop =>
                {
                    Stream<int> fromSecondStream = secondLoop.Map(static x => x + 1);

                    Stream<int> newFirstStream = selectorCell
                        .Map(v => (Mask(v) & 1) != 0 ? firstUserStream : fromSecondStream)
                        .SwitchS();

                    Stream<int> fromFirstStream = newFirstStream.Map(static x => x + 1);

                    Stream<int> newSecondStream = selectorCell
                        .Map(v => (Mask(v) & 2) != 0 ? secondUserStream : fromFirstStream)
                        .SwitchS();

                    return (newSecondStream, newFirstStream);
                });
#pragma warning restore SF1002 // The analyzer does not follow the selections of a switch.

            this.Stream = firstStream;
            this.second = new PairStreamNode(name: secondName, stream: secondStream, pair: this);

            // Each switch stays linked, thus a selection of a cycle throws in its transaction.
            this.KeepListeners.Add(firstStream.Listen(static _ => { }));
            this.KeepListeners.Add(secondStream.Listen(static _ => { }));
        }

        internal override Node Second => this.second;

        internal override void Compute()
        {
            this.SelectsACycle = Mask(this.selector.Value) == 0;

            if (this.SelectsACycle)
            {
                return;
            }

            int mask = Mask(this.selector.Old);

            if ((mask & 1) != 0 && this.firstUser.Fired)
            {
                this.Fire(this.firstUser.Value);
            }

            if ((mask & 2) != 0)
            {
                if (this.secondUser.Fired)
                {
                    this.second.Take(this.secondUser.Value);
                }
            }
            else if (this.Fired)
            {
                this.second.Take(this.Value + 1);
            }

            if ((mask & 1) == 0 && this.second.Fired)
            {
                this.Fire(this.second.Value + 1);
            }
        }

        internal override string Describe() =>
            $"{this.Name} = switchS pair by {this.selector.Name}, users {this.firstUser.Name} {this.secondUser.Name}";
    }

    // A switch of streams and a switch of cells. The switch of streams follows its user, or the
    // updates of the switch of cells. The switch of cells follows its user, or the hold of the switch
    // of streams. The switch of streams changes its selection at the end of the transaction, and the
    // switch of cells in the transaction. Thus, a transaction that moves the switch of cells to the
    // hold throws if the switch of streams follows the switch of cells at its start or end.
    private sealed class SwitchSAndSwitchCNode : SwitchPairNode
    {
        private readonly CellNode selector;
        private readonly StreamNode streamUser;
        private readonly CellNode cellUser;
        private readonly PairCellNode second;
        private int held;
        private int heldBefore;

        internal SwitchSAndSwitchCNode(
            string name,
            string secondName,
            CellNode selector,
            StreamNode streamUser,
            CellNode cellUser,
            int initial)
            : base(name)
        {
            this.selector = selector;
            this.streamUser = streamUser;
            this.cellUser = cellUser;
            this.held = initial;
            Cell<int> selectorCell = selector.Cell;
            Stream<int> streamUserStream = streamUser.Stream;
            Cell<int> cellUserCell = cellUser.Cell;

            // SF1002 reports a cycle here. The pair has a cycle only where the switch of cells
            // follows the hold while the switch of streams follows the switch of cells.
#pragma warning disable SF1002 // The analyzer does not follow the selections of a switch.
            (Cell<int> cellSwitchCell, Stream<int> streamSwitchStream) = Cell.Loop<int>()
                .WithCaptures(cellLoop =>
                {
                    Stream<int> updatesStream = OneFiring(cellLoop.Updates());

                    Stream<int> newStreamSwitchStream = selectorCell
                        .Map(v => (Mask(v) & 1) != 0 ? streamUserStream : updatesStream)
                        .SwitchS();

                    Cell<int> heldCell = newStreamSwitchStream.Hold(initial);

                    Cell<int> newCellSwitchCell = selectorCell
                        .Map(v => (Mask(v) & 2) != 0 ? cellUserCell : heldCell)
                        .SwitchC();

                    return (newCellSwitchCell, newStreamSwitchStream);
                });
#pragma warning restore SF1002 // The analyzer does not follow the selections of a switch.

            this.Stream = streamSwitchStream;

            this.second = new PairCellNode(
                name: secondName,
                cell: cellSwitchCell,
                pair: this,
                initial: (Mask(selector.Value) & 2) != 0 ? cellUser.Value : initial);

            // Each switch stays linked, thus a selection of a cycle throws in its transaction.
            this.KeepListeners.Add(streamSwitchStream.Listen(static _ => { }));
            this.KeepListeners.Add(cellSwitchCell.Listen(static _ => { }));
        }

        internal override Node Second => this.second;

        internal override void Begin()
        {
            base.Begin();
            this.heldBefore = this.held;
        }

        internal override void RollBack()
        {
            base.RollBack();
            this.held = this.heldBefore;
        }

        internal override void Compute()
        {
            int mask = Mask(this.selector.Value);
            bool streamFollowsUser = (Mask(this.selector.Old) & 1) != 0;
            bool cellFollowsUser = (mask & 2) != 0;
            this.SelectsACycle = !cellFollowsUser && (!streamFollowsUser || (mask & 1) == 0);

            if (this.SelectsACycle)
            {
                return;
            }

            if (streamFollowsUser)
            {
                if (this.streamUser.Fired)
                {
                    this.Fire(this.streamUser.Value);
                    this.held = this.Value;
                }

                this.second.Take(
                    fired: this.selector.Fired || (cellFollowsUser ? this.cellUser.Fired : this.Fired),
                    value: cellFollowsUser ? this.cellUser.Value : this.held);

                return;
            }

            this.second.Take(fired: this.selector.Fired || this.cellUser.Fired, value: this.cellUser.Value);

            if (this.second.Fired)
            {
                this.Fire(this.second.Value);
                this.held = this.Value;
            }
        }

        internal override string Describe() =>
            $"{this.Name} = switchS with switchC by {this.selector.Name}, users {this.streamUser.Name} {this.cellUser.Name}";
    }

    // The second switch of a pair of switches of streams. The pair computes it.
    private sealed class PairStreamNode : StreamNode
    {
        private readonly SwitchPairNode pair;

        internal PairStreamNode(string name, Stream<int> stream, SwitchPairNode pair)
            : base(name)
        {
            this.pair = pair;
            this.Stream = stream;
        }

        internal void Take(int value) => this.Fire(value);

        internal override void Compute()
        {
        }

        internal override string Describe() => $"{this.Name} = second switch of the pair {this.pair.Name}";
    }

    // The switch of cells of a pair. The pair computes it.
    private sealed class PairCellNode : CellNode
    {
        private readonly SwitchPairNode pair;

        internal PairCellNode(string name, Cell<int> cell, SwitchPairNode pair, int initial)
            : base(name)
        {
            this.pair = pair;
            this.Cell = cell;
            this.Init(initial);
        }

        internal void Take(bool fired, int value) => this.Set(fired: fired, value: value);

        internal override void Compute()
        {
        }

        internal override string Describe() => $"{this.Name} = switch of cells of the pair {this.pair.Name}";
    }

    // The updates of a cell fire one time in each transaction that changes the cell, with the
    // value at the end of the transaction.
    private sealed class UpdatesNode : StreamNode
    {
        private readonly CellNode cell;

        internal UpdatesNode(string name, CellNode cell)
            : base(name)
        {
            this.cell = cell;
            this.Stream = cell is PairCellNode ? SwitchPairNode.OneFiring(cell.Cell.Updates()) : cell.Cell.Updates();
        }

        internal override void Compute()
        {
            if (this.cell.Fired)
            {
                this.Fire(this.cell.Value);
            }
        }

        internal override string Describe() => $"{this.Name} = updates {this.cell.Name}";
    }

    private sealed class HoldNode : CellNode
    {
        private readonly StreamNode source;

        internal HoldNode(string name, StreamNode source, int initial)
            : base(name)
        {
            this.source = source;
            this.Cell = source.Stream.Hold(initial);
            this.Init(initial);
        }

        internal override void Compute() =>
            this.Set(fired: this.source.Fired, value: this.source.Fired ? this.source.Value : this.Old);

        internal override string Describe() => $"{this.Name} = hold {this.source.Name}";
    }

    private sealed class AccumNode : CellNode
    {
        private readonly StreamNode source;

        internal AccumNode(string name, StreamNode source, int initial)
            : base(name)
        {
            this.source = source;
            this.Cell = source.Stream.Accum(initialState: initial, f: F);
            this.Init(initial);
        }

        private static int F(int value, int state) => (state + value) % 13;

        internal override void Compute() =>
            this.Set(fired: this.source.Fired, value: this.source.Fired ? F(value: this.source.Value, state: this.Old) : this.Old);

        internal override string Describe() => $"{this.Name} = accum {this.source.Name}";
    }
}
