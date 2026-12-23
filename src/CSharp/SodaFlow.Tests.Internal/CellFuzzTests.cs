using System;
using System.Collections.Generic;
using System.Linq;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

// A seeded fuzzer for cells. Each seed makes a random graph, then does random steps.
//
// The graph has these nodes:
// - sinks, maps, lifts of two and three, and list lifts
// - SwitchC, Calm, held snapshots, and held SwitchS
// - pairs of SwitchC that read each other, in a direction that a selector chooses
// - rings of three or four SwitchC in one loop. A selector chooses which switches follow a cell
//   outside the ring, and which follow the switch before them. Some selections are real cycles
//
// The steps are:
// - sends in and out of transactions
// - listeners that start and stop in and out of transactions and in handlers
// - bodies and listeners that throw
// - listeners that the caller drops for the collector
//
// After each step, the value that Sample gives for each cell must agree with the model. The count
// and the last value of each listener must also agree with the model.
//
// The model keeps, for each cell, the value at the start of the transaction and the value at its
// end, and if the cell fired. It computes the nodes in the order of construction, because each node
// reads only nodes made before it. The two cells of a pair read each other. Thus, the first cell of
// the pair computes the two, in the direction that its selector chooses. A ring computes its cells
// in the same way. Where each switch of a ring follows the switch before it, the transaction must
// throw DependencyCycleException, and each cell keeps its value.
public sealed class CellFuzzTests
{
    private const int FirstSeed = 1;
    private const int SeedCount = 500;
    private const int Steps = 60;

    [Test]
    public void RandomCellGraphsAgreeWithTheModel()
    {
        string failures =
            FuzzSupport.RunSeeds(
                firstSeed: FirstSeed,
                count: SeedCount,
                run: static (seed, log) => new CellFuzz(seed: seed, log: log).Run(Steps));

        FuzzSupport.FailOn(failures);
    }

    private sealed class CellFuzz(int seed, in List<string> log)
    {
        private readonly List<string> log = log;
        private readonly Random random = new(seed);
        private readonly List<CellNode> cells = [];
        private readonly List<SinkNode> cellSinks = [];
        private readonly List<StreamSinkNode> streamSinks = [];
        private readonly List<FuzzSlot> slots = [];
        private readonly List<SwitchRingNode> rings = [];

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
            int streamCount = this.random.Next(minValue: 1, maxValue: 4);
            int cellCount = this.random.Next(minValue: 6, maxValue: 20);
            bool inTransaction = this.random.Next(2) == 0;
            this.log.Add($"build {cellCount} cells and {streamCount} stream sinks, in a transaction: {inTransaction}");

            if (inTransaction)
            {
                Transaction.RunVoid(() => this.BuildNodes(streamCount: streamCount, cellCount: cellCount));
            }
            else
            {
                this.BuildNodes(streamCount: streamCount, cellCount: cellCount);
            }

            this.log.AddRange(this.cells.Select(static node => $"node {node.Describe()}"));
            this.log.AddRange(this.slots.Select(static slot => $"node listen {slot.Name}->{slot.Node.Name}"));
            this.Check();
        }

        private void BuildNodes(int streamCount, int cellCount)
        {
            for (int i = 0; i < streamCount; i++)
            {
                this.streamSinks.Add(new StreamSinkNode($"s{i}"));
            }

            for (int i = 0; i < 2; i++)
            {
                this.AddCell(new SinkNode(name: $"c{this.cells.Count}", initial: this.random.Next(5)));
            }

            while (this.cells.Count < cellCount)
            {
                string name = $"c{this.cells.Count}";

                if (this.random.Next(12) == 0)
                {
                    int count = this.random.Next(minValue: 3, maxValue: 5);
                    CellNode selector = this.PickCell();

                    if (SwitchRingNode.Mask(selected: selector.Value, count: count) == 0)
                    {
                        continue;
                    }

                    SwitchRingNode ring = new(
                        name: name,
                        firstMemberNumber: this.cells.Count + 1,
                        selector: selector,
                        users: [.. Enumerable.Range(start: 0, count: count).Select(_ => this.PickCell())]);

                    this.rings.Add(ring);
                    this.AddCell(ring);

                    foreach (SwitchRingMemberNode member in ring.Members)
                    {
                        this.AddCell(member);
                    }

                    continue;
                }

                if (this.random.Next(10) == 0)
                {
                    SwitchPairFirstNode first = new(
                        name: name,
                        secondName: $"c{this.cells.Count + 1}",
                        selector: this.PickCell(),
                        firstUser: this.PickCell(),
                        secondUser: this.PickCell());

                    this.AddCell(first);
                    this.AddCell(first.Second);

                    continue;
                }

                CellNode node =
                    this.random.Next(9) switch
                    {
                        0 => new SinkNode(name: name, initial: this.random.Next(5)),
                        1 => new MapNode(name: name, source: this.PickCell(), k: this.random.Next(7)),
                        2 => new Lift2Node(name: name, a: this.PickCell(), b: this.PickCell()),
                        3 => new Lift3Node(name: name, a: this.PickCell(), b: this.PickCell(), c: this.PickCell()),
                        4 => new ListLiftNode(
                            name: name,
                            inputs:
                            [
                                .. Enumerable.Range(start: 0, count: this.random.Next(minValue: 1, maxValue: 5))
                                    .Select(_ => this.PickCell())
                            ]),
                        5 => new SwitchCNode(
                            name: name,
                            selector: this.PickCell(),
                            candidates:
                            [
                                .. Enumerable.Range(start: 0, count: this.random.Next(minValue: 1, maxValue: 4))
                                    .Select(_ => this.PickCell())
                            ]),
                        6 => new CalmNode(name: name, source: this.PickCell()),
                        7 => this.random.Next(2) == 0
                            ? new HeldSnapshotNode(name: name, trigger: this.PickStream(), source: this.PickCell())
                            : new HeldSnapshotNode(name: name, trigger: this.PickCell(), source: this.PickCell()),
                        _ => new HeldSwitchSNode(
                            name: name,
                            selector: this.PickCell(),
                            candidates:
                            [
                                .. Enumerable.Range(start: 0, count: this.random.Next(minValue: 1, maxValue: 3))
                                    .Select(_ => this.PickStream())
                            ])
                    };

                this.AddCell(node);
            }

            int listeners = this.random.Next(minValue: 1, maxValue: 5);

            for (int i = 0; i < listeners; i++)
            {
                FuzzSlot slot = this.NewSlot(this.PickCell());
                slot.Listen();
                slot.Expect(slot.Node.Value);
            }
        }

        private void AddCell(CellNode node)
        {
            this.cells.Add(node);

            if (node is SinkNode sink)
            {
                this.cellSinks.Add(sink);
            }
        }

        private CellNode PickCell() => this.cells[this.random.Next(this.cells.Count)];

        private StreamSinkNode PickStream() => this.streamSinks[this.random.Next(this.streamSinks.Count)];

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

        // A list of sends. A cell sink takes the last value that it gets, and a stream sink adds
        // the values that it gets, as its coalesce function does.
        private List<(SinkNode? Cell, StreamSinkNode? Stream, int Value)> RandomSends(int count)
        {
            List<(SinkNode?, StreamSinkNode?, int)> sends = [];

            for (int i = 0; i < count; i++)
            {
                sends.Add(
                    this.random.Next(3) == 0
                        ? (null, this.PickStream(), this.random.Next(minValue: 1, maxValue: 6))
                        : (this.cellSinks[this.random.Next(this.cellSinks.Count)], null, this.random.Next(5)));
            }

            return sends;
        }

        private static void Send(List<(SinkNode? Cell, StreamSinkNode? Stream, int Value)> sends)
        {
            foreach ((SinkNode? cell, StreamSinkNode? stream, int value) in sends)
            {
                if (cell != null)
                {
                    cell.Sink.Send(value);
                }
                else
                {
                    // ReSharper disable once NullableWarningSuppressionIsUsed - RandomSends sets the stream when it does not set the cell.
                    stream!.Sink.Send(value);
                }
            }
        }

        private static string Describe(IEnumerable<(SinkNode? Cell, StreamSinkNode? Stream, int Value)> sends) =>
            string.Join(separator: ", ", values: sends.Select(static s => $"{s.Cell?.Name ?? s.Stream?.Name}<-{s.Value}"));

        private void SendsInATransaction()
        {
            List<(SinkNode? Cell, StreamSinkNode? Stream, int Value)> sends =
                this.RandomSends(this.random.Next(minValue: 1, maxValue: 5));

            if (this.SelectsACycle(sends))
            {
                this.CycleTransaction(sends);

                return;
            }

            // Some listeners start or stop in the body, before the sends, and some in a handler.
            FuzzSlot? listenInBody = this.random.Next(5) == 0 ? this.NewSlot(this.PickCell()) : null;
            FuzzSlot? stopInBody = this.random.Next(8) == 0 ? this.PickActiveSlot() : null;
            FuzzSlot? handlerOwner = this.random.Next(5) == 0 ? this.PickActiveSlot() : null;
            FuzzSlot? listenInHandler = null;
            FuzzSlot? stopInHandler = null;

            if (handlerOwner != null && handlerOwner != stopInBody)
            {
                if (this.random.Next(2) == 0)
                {
                    listenInHandler = this.NewSlot(this.PickCell());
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

            // A handler that did not run leaves its action. The model knows if it ran: its cell fired.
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
        }

        private void OneSendOutsideATransaction()
        {
            List<(SinkNode? Cell, StreamSinkNode? Stream, int Value)> sends = this.RandomSends(1);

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
            FuzzSlot slot = this.NewSlot(this.PickCell());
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
            List<(SinkNode? Cell, StreamSinkNode? Stream, int Value)> sends =
                this.RandomSends(this.random.Next(minValue: 1, maxValue: 4));

            this.log.Add($"throwing body: {Describe(sends)}");

            ExpectThrow(() =>
                Transaction.RunVoid(() =>
                {
                    Send(sends);

                    throw new FuzzThrowException();
                }));
        }

        // One listener throws. If its cell fires, the transaction fails: each cell keeps its value.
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

            List<(SinkNode? Cell, StreamSinkNode? Stream, int Value)> sends =
                this.RandomSends(this.random.Next(minValue: 1, maxValue: 4));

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
            bool fails = thrower.Node.Fired;

            try
            {
                if (fails)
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

        // The model computes the sends, and then goes back. True when a ring selects a cycle.
        private bool SelectsACycle(List<(SinkNode? Cell, StreamSinkNode? Stream, int Value)> sends)
        {
            this.BeginModel();
            ApplySends(sends);
            this.ComputeModel();
            bool cycle = this.rings.Any(static ring => ring.SelectsACycle);
            this.RollBackModel();

            return cycle;
        }

        // A ring selects a real cycle. The transaction throws, and each cell keeps its value. A
        // listener can see a firing before the throw, with a value that the model does not have.
        private void CycleTransaction(List<(SinkNode? Cell, StreamSinkNode? Stream, int Value)> sends)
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
            foreach (CellNode cell in this.cells)
            {
                cell.Begin();
            }

            foreach (StreamSinkNode stream in this.streamSinks)
            {
                stream.Begin();
            }
        }

        private static void ApplySends(List<(SinkNode? Cell, StreamSinkNode? Stream, int Value)> sends)
        {
            foreach ((SinkNode? cell, StreamSinkNode? stream, int value) in sends)
            {
                if (cell != null)
                {
                    cell.Sent = value;
                }
                else
                {
                    // ReSharper disable once NullableWarningSuppressionIsUsed - RandomSends sets the stream when it does not set the cell.
                    stream!.Add(value);
                }
            }
        }

        private void ComputeModel()
        {
            foreach (CellNode cell in this.cells)
            {
                cell.Compute();
            }
        }

        private void RollBackModel()
        {
            foreach (CellNode cell in this.cells)
            {
                cell.RollBack();
            }

            foreach (StreamSinkNode stream in this.streamSinks)
            {
                stream.Begin();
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
            foreach (SwitchCNode switchNode in this.cells.OfType<SwitchCNode>())
            {
                switchNode.CheckMapped();
            }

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

    private sealed class StreamSinkNode(string name)
    {
        internal string Name { get; } = name;

        internal StreamSink<int> Sink { get; } = Stream.CreateSink<int>(static (a, b) => a + b);

        internal bool Fired { get; private set; }

        internal int Value { get; private set; }

        internal void Begin()
        {
            this.Fired = false;
            this.Value = 0;
        }

        internal void Add(int value)
        {
            this.Value = this.Fired ? this.Value + value : value;
            this.Fired = true;
        }
    }

    private abstract class CellNode(string name) : IFuzzNode
    {
        public string Name { get; } = name;

        // A subclass sets the cell in its constructor.
        internal Cell<int> Cell { get => field ?? throw new InvalidOperationException("The node has no cell."); init; }

        // The value at the start of the transaction.
        internal int Old { get; private set; }

        // The value at the end of the transaction, which is the value of the cell between
        // transactions.
        public int Value { get; set; }

        public bool Fired { get; protected set; }

        public IListener Listen(FuzzProbe probe) => FuzzProbe.Listen(cell: this.Cell, probe: probe);

        internal void Begin()
        {
            this.Old = this.Value;
            this.Fired = false;
        }

        internal void RollBack()
        {
            this.Value = this.Old;
            this.Fired = false;
        }

        internal abstract void Compute();

        internal abstract string Describe();
    }

    private sealed class SinkNode : CellNode
    {
        internal SinkNode(string name, int initial)
            : base(name)
        {
            this.Sink = SodaFlow.Cell.CreateSink(initial);
            this.Cell = this.Sink;
            this.Value = initial;
        }

        internal CellSink<int> Sink { get; }

        internal int? Sent { get; set; }

        internal override void Compute()
        {
            this.Fired = this.Sent.HasValue;
            this.Value = this.Sent ?? this.Old;
            this.Sent = null;
        }

        internal override string Describe() => $"{this.Name} = sink";
    }

    private sealed class MapNode : CellNode
    {
        private readonly CellNode source;
        private readonly int k;

        internal MapNode(string name, CellNode source, int k)
            : base(name)
        {
            this.source = source;
            this.k = k;
            this.Cell = source.Cell.Map(x => F(x: x, k: k));
            this.Value = F(x: source.Value, k: k);
        }

        private static int F(int x, int k) => (x * 3 + k) % 7;

        internal override void Compute()
        {
            this.Fired = this.source.Fired;
            this.Value = F(x: this.source.Value, k: this.k);
        }

        internal override string Describe() => $"{this.Name} = map {this.source.Name} (k {this.k})";
    }

    private sealed class Lift2Node : CellNode
    {
        private readonly CellNode a;
        private readonly CellNode b;

        internal Lift2Node(string name, CellNode a, CellNode b)
            : base(name)
        {
            this.a = a;
            this.b = b;
            this.Cell = a.Cell.Lift(cell2: b.Cell, f: F);
            this.Value = F(x: a.Value, y: b.Value);
        }

        private static int F(int x, int y) => (x + 2 * y) % 7;

        internal override void Compute()
        {
            this.Fired = this.a.Fired || this.b.Fired;
            this.Value = F(x: this.a.Value, y: this.b.Value);
        }

        internal override string Describe() => $"{this.Name} = lift {this.a.Name} {this.b.Name}";
    }

    private sealed class Lift3Node : CellNode
    {
        private readonly CellNode a;
        private readonly CellNode b;
        private readonly CellNode c;

        internal Lift3Node(string name, CellNode a, CellNode b, CellNode c)
            : base(name)
        {
            this.a = a;
            this.b = b;
            this.c = c;
            this.Cell = a.Cell.Lift(cell2: b.Cell, cell3: c.Cell, f: F);
            this.Value = F(x: a.Value, y: b.Value, z: c.Value);
        }

        private static int F(int x, int y, int z) => (x + 2 * y + 3 * z) % 7;

        internal override void Compute()
        {
            this.Fired = this.a.Fired || this.b.Fired || this.c.Fired;
            this.Value = F(x: this.a.Value, y: this.b.Value, z: this.c.Value);
        }

        internal override string Describe() => $"{this.Name} = lift {this.a.Name} {this.b.Name} {this.c.Name}";
    }

    private sealed class ListLiftNode : CellNode
    {
        private readonly List<CellNode> inputs;

        internal ListLiftNode(string name, List<CellNode> inputs)
            : base(name)
        {
            this.inputs = inputs;
            this.Cell = inputs.Select(static n => n.Cell).ToList().Lift().Map(F);
            this.Value = F([.. inputs.Select(static n => n.Value)]);
        }

        private static int F(IReadOnlyList<int> values)
        {
            int result = 0;

            for (int i = 0; i < values.Count; i++)
            {
                result = (result * 5 + values[i] + i) % 11;
            }

            return result;
        }

        internal override void Compute()
        {
            this.Fired = this.inputs.Any(static n => n.Fired);
            this.Value = F([.. this.inputs.Select(static n => n.Value)]);
        }

        internal override string Describe() =>
            $"{this.Name} = list lift {string.Join(separator: " ", values: this.inputs.Select(static n => n.Name))}";
    }

    // The selector picks a candidate. In the transaction where the selector changes, the switch
    // gives the value of the new candidate.
    // The cell of the node is a map after the switch. The function of the map records each value
    // that it gets. Each value must be a value that the switch holds at some time: before the
    // step, or after the transaction of the step, also a transaction that then fails (B153).
    private sealed class SwitchCNode : CellNode
    {
        private readonly CellNode selector;
        private readonly List<CellNode> candidates;
        private readonly List<int> mapped = [];
        private int computed;

        internal SwitchCNode(string name, CellNode selector, List<CellNode> candidates)
            : base(name)
        {
            this.selector = selector;
            this.candidates = candidates;
            Cell<int>[] inner = [.. candidates.Select(static n => n.Cell)];

            this.Cell = selector.Cell.Map(i => inner[i % inner.Length])
                .SwitchC()
                .Map(v =>
                {
                    this.mapped.Add(v);

                    return v;
                });

            this.Value = this.Current().Value;
            this.computed = this.Value;
        }

        private CellNode Current() => this.candidates[this.selector.Value % this.candidates.Count];

        internal override void Compute()
        {
            CellNode current = this.Current();
            this.Fired = this.selector.Fired || current.Fired;
            this.Value = current.Value;
            this.computed = this.Value;
        }

        // The model keeps the value from before the step, and the value that the transaction of the
        // step computed. The function must get no other value.
        internal void CheckMapped()
        {
            foreach (int v in this.mapped)
            {
                if (v != this.Old && v != this.Value && v != this.computed)
                {
                    throw new FuzzMismatchException(
                        $"{this.Describe()}: the map got {v}, which the switch does not hold. The model has "
                        + $"{this.Old} before the step and {this.computed} after its transaction.");
                }
            }

            this.mapped.Clear();
        }

        internal override string Describe() =>
            $"{this.Name} = switchC by {this.selector.Name} of {string.Join(separator: " ", values: this.candidates.Select(static n => n.Name))}";
    }

    // Calm keeps the value that it sent last, and fires only for a different value.
    private sealed class CalmNode : CellNode
    {
        private readonly CellNode source;

        internal CalmNode(string name, CellNode source)
            : base(name)
        {
            this.source = source;
            this.Cell = source.Cell.Calm();
            this.Value = source.Value;
        }

        internal override void Compute()
        {
            this.Fired = this.source.Fired && this.source.Value != this.Old;
            this.Value = this.source.Value;
        }

        internal override string Describe() => $"{this.Name} = calm {this.source.Name}";
    }

    // A snapshot reads the value of the cell at the start of the transaction. The trigger is a stream
    // sink, or the updates of a cell of the graph. The update of a held or derived cell arrives after
    // all the ranked entries of the transaction. Thus, in the graphs of this fuzzer, each snapshot
    // fires before its source has the new value. A Snapshot that reads the new value does not fail
    // here. StreamFuzzTests finds it, because a handler there can start a listener late.
    private sealed class HeldSnapshotNode : CellNode
    {
        private readonly Func<bool> triggerFired;
        private readonly Func<int> triggerValue;
        private readonly string triggerName;
        private readonly CellNode source;

        internal HeldSnapshotNode(string name, StreamSinkNode trigger, CellNode source)
            : base(name)
        {
            this.triggerFired = () => trigger.Fired;
            this.triggerValue = () => trigger.Value;
            this.triggerName = trigger.Name;
            this.source = source;
            this.Cell = trigger.Sink.Snapshot(cell: source.Cell, f: F).Hold(0);
        }

        internal HeldSnapshotNode(string name, CellNode trigger, CellNode source)
            : base(name)
        {
            this.triggerFired = () => trigger.Fired;
            this.triggerValue = () => trigger.Value;
            this.triggerName = $"updates {trigger.Name}";
            this.source = source;
            this.Cell = trigger.Cell.Updates().Snapshot(cell: source.Cell, f: F).Hold(0);
        }

        private static int F(int s, int c) => (s + c) % 7;

        internal override void Compute()
        {
            this.Fired = this.triggerFired();
            this.Value = this.Fired ? F(s: this.triggerValue(), c: this.source.Old) : this.Old;
        }

        internal override string Describe() => $"{this.Name} = hold (snapshot {this.triggerName} {this.source.Name})";
    }

    // SwitchS fires the stream that the selector held at the start of the transaction.
    private sealed class HeldSwitchSNode : CellNode
    {
        private readonly CellNode selector;
        private readonly List<StreamSinkNode> candidates;

        internal HeldSwitchSNode(string name, CellNode selector, List<StreamSinkNode> candidates)
            : base(name)
        {
            this.selector = selector;
            this.candidates = candidates;
            Stream<int>[] inner = [.. candidates.Select(static Stream<int> (n) => n.Sink)];
            this.Cell = selector.Cell.Map(i => inner[i % inner.Length]).SwitchS().Hold(0);
        }

        internal override void Compute()
        {
            StreamSinkNode current = this.candidates[this.selector.Old % this.candidates.Count];
            this.Fired = current.Fired;
            this.Value = current.Fired ? current.Value : this.Old;
        }

        internal override string Describe() =>
            $"{this.Name} = hold (switchS by {this.selector.Name} of {string.Join(separator: " ", values: this.candidates.Select(static n => n.Name))})";
    }

    // A ring of switches of cells in one loop. Switch k follows user k, or the cell of the switch
    // before it in the ring. Bit k of the mask that the selector gives chooses the user. Mask 0
    // selects a real cycle. This node is the cell of switch 0. It computes the other cells.
    private sealed class SwitchRingNode : CellNode
    {
        private readonly CellNode selector;
        private readonly CellNode[] users;

        // ReSharper disable once CollectionNeverQueried.Local - The list keeps the listeners alive.
        private readonly List<IListener> keepListeners = [];

        internal SwitchRingNode(string name, int firstMemberNumber, CellNode selector, CellNode[] users)
            : base(name)
        {
            this.selector = selector;
            this.users = users;
            int count = users.Length;
            Cell<int> selectorCell = selector.Cell;
            Cell<int>[] userCells = [.. users.Select(static user => user.Cell)];

            // SF1002 reports a cycle here. The ring has a cycle only for a mask of 0.
#pragma warning disable SF1002 // The analyzer does not follow the selections of a switch.
            (Cell<int> _, Cell<int>[] ringCells) = SodaFlow.Cell.Loop<int>()
                .WithCaptures(lastLoop =>
                {
                    Cell<int>[] newCells = new Cell<int>[count];
                    Cell<int> beforeCell = lastLoop;

                    for (int k = 0; k < count; k++)
                    {
                        int index = k;
                        Cell<int> userCell = userCells[k];
                        Cell<int> previousCell = beforeCell;

                        newCells[k] = selectorCell
                            .Map(v => (Mask(selected: v, count: count) & (1 << index)) != 0 ? userCell : previousCell)
                            .SwitchC()
                            .Map(x => G(x: x, k: index));

                        beforeCell = newCells[k];
                    }

                    return (newCells[count - 1], newCells);
                });
#pragma warning restore SF1002 // The analyzer does not follow the selections of a switch.

            this.Cell = ringCells[0];

            this.Members =
            [
                .. Enumerable.Range(start: 1, count: count - 1)
                    .Select(k => new SwitchRingMemberNode(name: $"c{firstMemberNumber + k - 1}", cell: ringCells[k], ring: this))
            ];

            // Each switch stays linked, thus a selection of a cycle throws in its transaction.
            foreach (Cell<int> ringCell in ringCells)
            {
                this.keepListeners.Add(ringCell.Listen(static _ => { }));
            }

            this.Compute();
        }

        internal SwitchRingMemberNode[] Members { get; }

        internal bool SelectsACycle { get; private set; }

        // A mask has bit k for each switch k that follows its user.
        internal static int Mask(int selected, int count)
        {
            int[] masks = count == 3 ? [1, 2, 3, 4, 5, 6, 0] : [1, 6, 9, 10, 5, 12, 0];

            return masks[(selected % 7 + 7) % 7];
        }

        private static int G(int x, int k) => (x * (k + 2) + k + 1) % 7;

        // A switch fires when the selector fires, or when the cell that it follows fires. The
        // computation starts at a switch that follows its user, and goes around the ring.
        internal override void Compute()
        {
            int count = this.users.Length;
            int mask = Mask(selected: this.selector.Value, count: count);
            this.SelectsACycle = mask == 0;

            if (this.SelectsACycle)
            {
                return;
            }

            int start = 0;

            while ((mask & (1 << start)) == 0)
            {
                start++;
            }

            int[] values = new int[count];
            bool[] fired = new bool[count];

            for (int step = 0; step < count; step++)
            {
                int k = (start + step) % count;
                int before = (k + count - 1) % count;
                bool followsUser = (mask & (1 << k)) != 0;
                int input = followsUser ? this.users[k].Value : values[before];
                bool inputFired = followsUser ? this.users[k].Fired : fired[before];
                values[k] = G(x: input, k: k);
                fired[k] = this.selector.Fired || inputFired;
            }

            this.Value = values[0];
            this.Fired = fired[0];

            for (int k = 1; k < count; k++)
            {
                this.Members[k - 1].Set(value: values[k], fired: fired[k]);
            }
        }

        internal override string Describe() =>
            $"{this.Name} = switchC ring of {this.users.Length} by {this.selector.Name}, users "
            + string.Join(separator: " ", values: this.users.Select(static user => user.Name));
    }

    // A cell of a ring after the first. The first cell computes it.
    private sealed class SwitchRingMemberNode : CellNode
    {
        private readonly SwitchRingNode ring;

        internal SwitchRingMemberNode(string name, Cell<int> cell, SwitchRingNode ring)
            : base(name)
        {
            this.ring = ring;
            this.Cell = cell;
        }

        internal void Set(int value, bool fired)
        {
            this.Value = value;
            this.Fired = fired;
        }

        internal override void Compute()
        {
        }

        internal override string Describe() => $"{this.Name} = cell of the ring {this.ring.Name}";
    }

    // The first cell of two SwitchC that read each other. Where the selector is even, the first cell
    // follows its user cell, and the second cell follows the first cell. Otherwise, the direction is
    // the reverse. A change of the selector reverses the two links in one transaction.
    private sealed class SwitchPairFirstNode : CellNode
    {
        private readonly CellNode selector;
        private readonly CellNode firstUser;
        private readonly CellNode secondUser;

        internal SwitchPairFirstNode(
            string name,
            string secondName,
            CellNode selector,
            CellNode firstUser,
            CellNode secondUser)
            : base(name)
        {
            this.selector = selector;
            this.firstUser = firstUser;
            this.secondUser = secondUser;
            Cell<int> selectorCell = selector.Cell;
            Cell<int> firstUserCell = firstUser.Cell;
            Cell<int> secondUserCell = secondUser.Cell;

            // SF1002 reports a cycle here. The two switches never select the two links at the same time.
#pragma warning disable SF1002 // The analyzer does not follow the selections of a switch.
            (Cell<int> secondCell, Cell<int> firstCell) = SodaFlow.Cell.Loop<int>()
                .WithCaptures(secondLoop =>
                {
                    Cell<int> fromSecondCell = secondLoop.Map(FromSecond);

                    Cell<int> firstSwitchCell = selectorCell
                        .Map(v => IsForward(v) ? firstUserCell : fromSecondCell)
                        .SwitchC();

                    Cell<int> fromFirstCell = firstSwitchCell.Map(FromFirst);

                    Cell<int> secondSwitchCell = selectorCell
                        .Map(v => IsForward(v) ? fromFirstCell : secondUserCell)
                        .SwitchC();

                    return (secondSwitchCell, firstSwitchCell);
                });
#pragma warning restore SF1002 // The analyzer does not follow the selections of a switch.

            this.Cell = firstCell;
            this.Second = new SwitchPairSecondNode(name: secondName, cell: secondCell, first: this);
            this.Compute();
        }

        internal SwitchPairSecondNode Second { get; }

        private static bool IsForward(int selected) => selected % 2 == 0;

        private static int FromFirst(int x) => (x * 3 + 1) % 7;

        private static int FromSecond(int x) => (x * 5 + 2) % 7;

        // A switch fires when its selector fires, or when the cell that it follows fires.
        internal override void Compute()
        {
            bool selectorFired = this.selector.Fired;

            if (IsForward(this.selector.Value))
            {
                this.Value = this.firstUser.Value;
                this.Fired = selectorFired || this.firstUser.Fired;
                this.Second.Set(value: FromFirst(this.Value), fired: selectorFired || this.Fired);

                return;
            }

            bool secondFired = selectorFired || this.secondUser.Fired;
            this.Second.Set(value: this.secondUser.Value, fired: secondFired);
            this.Value = FromSecond(this.secondUser.Value);
            this.Fired = selectorFired || secondFired;
        }

        internal override string Describe() =>
            $"{this.Name} = switchC pair with {this.Second.Name} by {this.selector.Name}, users {this.firstUser.Name} "
            + $"and {this.secondUser.Name}";
    }

    // The second cell of a pair. The first cell computes it.
    private sealed class SwitchPairSecondNode : CellNode
    {
        private readonly SwitchPairFirstNode first;

        internal SwitchPairSecondNode(string name, Cell<int> cell, SwitchPairFirstNode first)
            : base(name)
        {
            this.first = first;
            this.Cell = cell;
        }

        internal void Set(int value, bool fired)
        {
            this.Value = value;
            this.Fired = fired;
        }

        internal override void Compute()
        {
        }

        internal override string Describe() => $"{this.Name} = second of the pair {this.first.Name}";
    }
}
