using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TUnit.Assertions;

namespace SodaFlow.Tests.Internal;

// The fuzzers make a random graph and random steps from a seed. A model that is simple enough to
// read gives the expected value of each cell and each firing. A failure names the seed and the
// last steps, thus a run with that seed alone gives the same failure again.
internal static class FuzzSupport
{
    private const int StepsInReport = 20;

    // Runs each seed from firstSeed. Gives an empty string if each seed passed. Otherwise, gives
    // the number of seeds that failed, then one message for each. The run continues after a
    // failure, thus one report shows each seed that fails. A hang stops the run, because a thread of
    // that seed can still hold the transaction lock. Then no transaction can run in the process
    // again. Thus, a hang writes the report and ends the process at once.
    internal static string RunSeeds(int firstSeed, int count, Action<int, List<string>> run)
    {
        List<string> failures = [];
        int seedsRun = 0;
        bool hung = false;

        for (int seed = firstSeed; seed < firstSeed + count && !hung; seed++)
        {
            List<string> log = [];
            seedsRun++;

            try
            {
                run(arg1: seed, arg2: log);
            }
            catch (Exception e)
            {
                hung = e is FuzzHangException;
                failures.Add(Failure(seed: seed, log: log, e: e));
            }
        }

        if (failures.Count == 0)
        {
            return string.Empty;
        }

        string stop = hung ? $" The run stopped after seed {firstSeed + seedsRun - 1}, because it hung." : string.Empty;

        string report = $"{failures.Count} of {seedsRun} seeds failed.{stop}{Environment.NewLine}"
            + string.Join(separator: Environment.NewLine, values: failures);

        if (hung)
        {
#if NETFRAMEWORK
            // On .NET Framework, FailFast does not write its message to the error output. The test
            // framework keeps what a test writes to Console.Error, and the process ends before it
            // shows it. Thus, the report goes to the error output of the process here.
            using (System.IO.Stream error = Console.OpenStandardError())
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(report + Environment.NewLine);
                error.Write(buffer: bytes, offset: 0, count: bytes.Length);
            }
#endif
            Environment.FailFast(report);
        }

        return report;
    }

    // Fails the test with the whole report. An assertion that compares the report with an empty
    // string does not show a long report. Thus, the count of failed seeds does not show.
    internal static void FailOn(string failures)
    {
        if (failures.Length > 0)
        {
            Assert.Fail(failures);
        }
    }

    // The log has the lines of the build first, then one line for each step.
    private static string Failure(int seed, List<string> log, Exception e)
    {
        List<string> graph = log.FindAll(static line => line.StartsWith(value: "node ", comparisonType: StringComparison.Ordinal));
        int steps = log.FindAll(static line => !IsBuildLine(line)).Count;
        int first = Math.Max(val1: 0, val2: log.Count - StepsInReport);

        return $"Seed {seed} failed at step {steps}: {e.GetType().Name}: {e.Message}{Environment.NewLine}"
            + $"  Graph:{Environment.NewLine}    "
            + string.Join(separator: Environment.NewLine + "    ", values: graph)
            + $"{Environment.NewLine}  Last steps:{Environment.NewLine}    "
            + string.Join(separator: Environment.NewLine + "    ", values: log.GetRange(index: first, count: log.Count - first));
    }

    private static bool IsBuildLine(string line) =>
        line.StartsWith(value: "build ", comparisonType: StringComparison.Ordinal)
        || line.StartsWith(value: "node ", comparisonType: StringComparison.Ordinal)
        || line.StartsWith(value: "start ", comparisonType: StringComparison.Ordinal);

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

// A thread of the fuzzer did not end in time. The run stops at this seed.
// ReSharper disable once ClassNeverInstantiated.Global - Only ThreadFuzzTests throws it.
// ReSharper disable once MemberCanBeFileLocal - ThreadFuzzTests throws it.
internal sealed class FuzzHangException(string message) : Exception(message);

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

    // ReSharper disable once UnusedMember.Global - Only the fuzzers of SodaFlow.Tests.Internal listen to a stream.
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

    // The count of firings when the listener stopped, or null while it listens.
    private int? countAtStop;

    internal void Listen()
    {
        this.countAtStop = null;
        this.Listener = this.Node.Listen(this.Probe);
    }

    internal void Expect(int value)
    {
        this.expectedCount++;
        this.expectedLast = value;
    }

    internal void Stop()
    {
        this.countAtStop = this.Probe.Count;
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

    // A transaction failed, and the model has no value for it. The listener can have one firing
    // more than the model, with any value.
    internal void AcceptAnyZeroOrOne()
    {
        if (this.Probe.Count == this.expectedCount)
        {
            return;
        }

        if (this.Probe.Count != this.expectedCount + 1)
        {
            throw new FuzzMismatchException(
                $"{this.Name} on {this.Node.Name}: saw {this.Probe.Count} firings; the model allows {this.expectedCount} or one more.");
        }

        this.Expect(this.Probe.Last);
    }

    // A handler stopped this listener in the transaction. The order of the handlers is not part of
    // the contract, thus the listener can get the firing of the transaction before the stop. A
    // listener that stopped gets nothing after the stop.
    internal void AcceptZeroOrOneBeforeTheStop(bool fired, int value)
    {
        if (this.countAtStop is { } atStop && this.Probe.Count != atStop)
        {
            throw new FuzzMismatchException(
                $"{this.Name} on {this.Node.Name}: saw {this.Probe.Count - atStop} firings after its stop.");
        }

        this.AcceptZeroOrOne(fired: fired, value: value);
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
