using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SodaFlow.Tests.Internal;

// The fuzzers make a random graph and random steps from a seed. A model that is simple enough to
// read gives the expected value of each cell and each firing. A failure names the seed and the
// last steps, thus a run with that seed alone gives the same failure again.
internal static class FuzzSupport
{
    private const int StepsInReport = 20;

    // Runs each seed from firstSeed, and gives one message for each seed that failed. The run
    // continues after a failure, thus one report shows each seed that fails.
    internal static List<string> RunSeeds(int firstSeed, int count, Action<int, List<string>> run)
    {
        List<string> failures = [];

        for (int seed = firstSeed; seed < firstSeed + count; seed++)
        {
            List<string> log = [];

            try
            {
                run(arg1: seed, arg2: log);
            }
            catch (Exception e)
            {
                int first = Math.Max(val1: 0, val2: log.Count - StepsInReport);

                // The lines of the graph come first, and each starts with "node".
                List<string> graph = log.FindAll(static line => line.StartsWith(value: "node ", comparisonType: StringComparison.Ordinal));

                failures.Add(
                    $"Seed {seed} failed at step {log.Count}: {e.GetType().Name}: {e.Message}{Environment.NewLine}"
                    + $"  Graph:{Environment.NewLine}    "
                    + string.Join(separator: Environment.NewLine + "    ", values: graph)
                    + $"{Environment.NewLine}  Last steps:{Environment.NewLine}    "
                    + string.Join(separator: Environment.NewLine + "    ", values: log.GetRange(index: first, count: log.Count - first)));
            }
        }

        return failures;
    }

    // A full collection, two times, with the finalizers between. A listener that nothing holds is
    // then gone.
    internal static void CollectGarbage()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}

// The model does not agree with the graph.
internal sealed class FuzzMismatchException(string message) : Exception(message);

// A listener or a transaction body throws this on purpose.
internal sealed class FuzzThrowException() : Exception("A throw that the fuzzer asked for.");

// What a listener saw. The handler reads Throw and OnFire, thus a step can make one handler throw,
// or listen or stop a listener from inside a handler.
internal sealed class FuzzProbe
{
    internal int Count { get; private set; }

    internal int Last { get; private set; }

    internal bool Throw { get; set; }

    internal Action? OnFire { get; set; }

    private void Fire(int value)
    {
        this.Count++;
        this.Last = value;

        Action? onFire = this.OnFire;
        this.OnFire = null;
        onFire?.Invoke();

        if (this.Throw)
        {
            throw new FuzzThrowException();
        }
    }

    // The listen is in a method of its own. Thus, no local of the caller holds the listener, and a
    // collection can take it when the caller drops it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static IListener Listen(Cell<int> cell, FuzzProbe probe) => cell.Listen(probe.Fire);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static IListener Listen(Stream<int> stream, FuzzProbe probe) => stream.Listen(probe.Fire);
}

// A node of a model: a cell or a stream. Fired tells if it fired in the transaction, and Value is
// its value at the end of the transaction, or the value that it fired.
internal interface IFuzzNode
{
    string Name { get; }

    bool Fired { get; }

    int Value { get; }

    IListener Listen(FuzzProbe probe);
}

// A listener, and the firings that the model expects it to get.
internal sealed class FuzzSlot(string name, IFuzzNode node)
{
    private int expectedCount;
    private int expectedLast;

    internal string Name { get; } = name;

    internal IFuzzNode Node { get; } = node;

    internal FuzzProbe Probe { get; } = new();

    internal IListener? Listener { get; set; }

    internal void Listen() => this.Listener = this.Node.Listen(this.Probe);

    internal void Expect(int value)
    {
        this.expectedCount++;
        this.expectedLast = value;
    }

    internal void Stop()
    {
        this.Listener?.Dispose();
        this.Listener = null;
    }

    // The listener can have one firing more than the model, if the model says that its cell
    // fired. The model then takes what the listener saw.
    internal void AcceptZeroOrOne(bool fired, int value)
    {
        if (this.Probe.Count == this.expectedCount)
        {
            return;
        }

        if (!fired || this.Probe.Count != this.expectedCount + 1 || this.Probe.Last != value)
        {
            throw new FuzzMismatchException(
                $"{this.Name} on {this.Node.Name}: saw {this.Probe.Count} firings, last {this.Probe.Last}; "
                + $"the model allows {this.expectedCount}, or one more with {value} only if the node fired ({fired}).");
        }

        this.Expect(value);
    }

    internal void Check()
    {
        if (this.Probe.Count != this.expectedCount || (this.expectedCount > 0 && this.Probe.Last != this.expectedLast))
        {
            throw new FuzzMismatchException(
                $"{this.Name} on {this.Node.Name} (listening: {this.Listener != null}): saw {this.Probe.Count} "
                + $"firings, last {this.Probe.Last}; the model has {this.expectedCount}, last {this.expectedLast}.");
        }
    }
}
