using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

// A seeded fuzzer for threads. Four threads work on one graph at the same time. Each thread does a
// sequence of steps from the seed. A step sends, samples, starts a listener, stops a listener, or
// drops a listener for the collector.
//
// The seed does not set the interleaving of the threads. Thus, the checks are invariants that hold
// for each interleaving.
//
// - Two cell sinks get the same value in one transaction each time. A lift of the two, and each
//   firing of a listener on it, never shows two different values.
// - An accum adds positive values. Each listener on it sees a larger value at each firing. On one
//   thread, a sample never gives less than an earlier sample.
// - A switch picks one of the two cell sinks. In one transaction, its value is the value of the
//   two.
// - At the end, the accum holds the sum of all the values that the threads sent. Each listener
//   that still listens has the last value.
// - No thread stops for longer than the timeout.
public sealed class ThreadFuzzTests
{
    private const int FirstSeed = 1;
    private const int SeedCount = 20;
    private const int Threads = 4;
    private const int StepsPerThread = 300;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Test]
    public void FourThreadsOnOneGraphKeepTheInvariants()
    {
        string failures =
            FuzzSupport.RunSeeds(
                firstSeed: FirstSeed,
                count: SeedCount,
                run: static (seed, log) => new ThreadFuzz(seed: seed, log: log).Run());

        FuzzSupport.FailOn(failures);
    }

    private sealed class ThreadFuzz
    {
        private readonly int seed;
        private readonly ICollection<string> log;
        private readonly CellSink<int> firstCellSink = Cell.CreateSink(0);
        private readonly CellSink<int> secondCellSink = Cell.CreateSink(0);
        private readonly CellSink<int> selectorCellSink = Cell.CreateSink(0);
        private readonly StreamSink<int> counterStreamSink = Stream.CreateSink<int>(static (x, y) => x + y);
        private readonly ConcurrentQueue<string> violations = new();
        private readonly Cell<(int, int)> pairCell;
        private readonly Cell<int> totalCell;
        private readonly Cell<int> switchedCell;
        private int nextPairValue;
        private long sent;

        internal ThreadFuzz(int seed, ICollection<string> log)
        {
            this.seed = seed;
            this.log = log;
            this.pairCell = this.firstCellSink.Lift(cell2: this.secondCellSink, f: static (x, y) => (x, y));
            this.totalCell = this.counterStreamSink.Accum(initialState: 0, f: static (v, s) => s + v);

            this.switchedCell =
                this.selectorCellSink.Map(i => i % 2 == 0 ? (Cell<int>)this.firstCellSink : this.secondCellSink)
                    .SwitchC();
        }

        internal void Run()
        {
            this.log.Add($"start {Threads} threads, {StepsPerThread} steps each");

            Worker[] workers = [.. Enumerable.Range(start: 0, count: Threads).Select(i => new Worker(fuzz: this, seed: this.seed * 100 + i))];
            Thread[] threads = [.. workers.Select(static w => new Thread(w.Run) { IsBackground = true })];

            foreach (Thread thread in threads)
            {
                thread.Start();
            }

            if (threads.Any(static thread => !thread.Join(Timeout)))
            {
                throw new FuzzHangException($"A thread did not end in {Timeout.TotalSeconds} seconds.");
            }

            foreach (Worker worker in workers)
            {
                if (worker.Error != null)
                {
                    throw new FuzzMismatchException($"A thread threw: {worker.Error}");
                }
            }

            if (!this.violations.IsEmpty)
            {
                throw new FuzzMismatchException(string.Join(separator: " | ", values: this.violations.Take(5)));
            }

            this.log.Add("end of the threads");
            this.CheckEnd(workers);
        }

        private void CheckEnd(IEnumerable<Worker> workers)
        {
            int finalTotal = this.totalCell.Sample();
            (int x, int y) finalPair = this.pairCell.Sample();

            if (finalTotal != Interlocked.Read(ref this.sent))
            {
                throw new FuzzMismatchException($"The accum has {finalTotal}, and the threads sent {this.sent}.");
            }

            foreach (Worker worker in workers)
            {
                foreach (ThreadListener listener in worker.Active)
                {
                    int expected = listener.Target switch
                    {
                        Target.Pair => finalPair.x,
                        Target.Total => finalTotal,
                        Target.Switched => this.switchedCell.Sample(),
                        _ => throw new InvalidOperationException($"The target {listener.Target} is not known.")
                    };

                    if (listener.Last != expected)
                    {
                        throw new FuzzMismatchException(
                            $"A listener on {listener.Target} has the last value {listener.Last}; the cell has {expected}.");
                    }
                }
            }
        }

        private void Violation(string message) => this.violations.Enqueue(message);

        private enum Target
        {
            Pair,
            Total,
            Switched
        }

        // A listener that more than one thread can fire. A lock keeps its fields consistent.
        private sealed class ThreadListener(in ThreadFuzz fuzz, Target target)
        {
            private readonly ThreadFuzz fuzz = fuzz;

            // ReSharper disable once ChangeFieldTypeToSystemThreadingLock - The project also targets .NET 4.7.2 and .NET 6, which do not have System.Threading.Lock.
            private readonly object gate = new();
            private int last = -1;

            internal Target Target { get; } = target;

            // Listen sets the listener after it makes this object.
            internal IListener Listener { get => field ?? throw new InvalidOperationException("The listener is not set."); set; }

            internal int Last
            {
                get
                {
                    lock (this.gate)
                    {
                        return this.last;
                    }
                }
            }

            internal void OnPair((int X, int Y) value)
            {
                if (value.X != value.Y)
                {
                    this.fuzz.Violation($"A listener on the lift saw ({value.X}, {value.Y}).");
                }

                lock (this.gate)
                {
                    this.last = value.X;
                }
            }

            internal void OnTotal(int value)
            {
                lock (this.gate)
                {
                    if (value <= this.last)
                    {
                        this.fuzz.Violation($"A listener on the accum saw {value} after {this.last}.");
                    }

                    this.last = value;
                }
            }

            internal void OnSwitched(int value)
            {
                lock (this.gate)
                {
                    this.last = value;
                }
            }
        }

        private sealed class Worker(in ThreadFuzz fuzz, int seed)
        {
            private readonly ThreadFuzz fuzz = fuzz;
            private readonly Random random = new(seed);
            private int lastSampledTotal;

            internal List<ThreadListener> Active { get; } = [];

            internal Exception? Error { get; private set; }

            internal void Run()
            {
                try
                {
                    for (int step = 0; step < StepsPerThread; step++)
                    {
                        this.Step();
                    }
                }
                catch (Exception e)
                {
                    this.Error = e;
                }
            }

            private void Step()
            {
                switch (this.random.Next(100))
                {
                    case < 25:
                        this.SendToThePair();

                        break;

                    case < 45:
                        this.SendToTheCounter();

                        break;

                    case < 52:
                        this.SendTwoInOneTransaction();

                        break;

                    case < 57:
                        this.fuzz.selectorCellSink.Send(this.random.Next(10));

                        break;

                    case < 70:
                        this.Listen();

                        break;

                    case < 78:
                        this.Stop();

                        break;

                    case < 97:
                        this.Sample();

                        break;

                    default:
                        this.DropAndCollect();

                        break;
                }
            }

            private void SendToThePair()
            {
                int value = Interlocked.Increment(ref this.fuzz.nextPairValue);

                Transaction.RunVoid(() =>
                {
                    this.fuzz.firstCellSink.Send(value);
                    this.fuzz.secondCellSink.Send(value);
                });
            }

            private void SendToTheCounter()
            {
                int value = this.random.Next(minValue: 1, maxValue: 4);
                this.fuzz.counterStreamSink.Send(value);
                Interlocked.Add(location1: ref this.fuzz.sent, value: value);
            }

            // Two sends in one transaction, which the coalesce function of the sink adds.
            private void SendTwoInOneTransaction()
            {
                Transaction.RunVoid(() =>
                {
                    this.fuzz.counterStreamSink.Send(1);
                    this.fuzz.counterStreamSink.Send(2);
                });

                Interlocked.Add(location1: ref this.fuzz.sent, value: 3);
            }

            private void Listen()
            {
                Target target = (Target)this.random.Next(3);
                ThreadListener listener = new(fuzz: this.fuzz, target: target);

                listener.Listener = target switch
                {
                    Target.Pair => this.fuzz.pairCell.Listen(listener.OnPair),
                    Target.Total => this.fuzz.totalCell.Listen(listener.OnTotal),
                    Target.Switched => this.fuzz.switchedCell.Listen(listener.OnSwitched),
                    _ => throw new InvalidOperationException($"The target {target} is not known.")
                };

                this.Active.Add(listener);
            }

            private void Stop()
            {
                if (this.Active.Count == 0)
                {
                    return;
                }

                int index = this.random.Next(this.Active.Count);
                this.Active[index].Listener.Dispose();
                this.Active.RemoveAt(index);
            }

            private void Sample()
            {
                (int x, int y) = this.fuzz.pairCell.Sample();

                if (x != y)
                {
                    this.fuzz.Violation($"A sample of the lift gave ({x}, {y}).");
                }

                int sampledTotal = this.fuzz.totalCell.Sample();

                if (sampledTotal < this.lastSampledTotal)
                {
                    this.fuzz.Violation($"A sample of the accum gave {sampledTotal} after {this.lastSampledTotal}.");
                }

                this.lastSampledTotal = sampledTotal;

                // The two sinks always hold the same value, thus the switch has it too. The two
                // samples are in one transaction, thus no other thread can send between them.
                (int switched, int a) =
                    Transaction.Run(() => (this.fuzz.switchedCell.Sample(), this.fuzz.firstCellSink.Sample()));

                if (switched != a)
                {
                    this.fuzz.Violation($"In one transaction, the switch gave {switched} and its source gave {a}.");
                }
            }

            private void DropAndCollect()
            {
                if (this.Active.Count > 0)
                {
                    this.Active.RemoveAt(this.random.Next(this.Active.Count));
                }

                GC.Collect();
            }
        }
    }
}
