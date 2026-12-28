using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

/// <summary>
///     Runs each strategy of the library through random sends, ends, failures,
///     and cancellations. It compares the pipeline with a model of the schedule
///     after each step.
/// </summary>
/// <remarks>
///     The model knows only the schedule: which values run, which values wait, and
///     which values end as canceled. From the pipeline, the test reads the starts,
///     the results and the errors in sequence, the items, and each Execute Task. Each operation observes its
///     token, and each step runs on the thread of the test. Thus, each step ends
///     before the next one, and the comparison needs no wait.
/// </remarks>
public sealed class StrategyModelTests
{
    private const int Seeds = 1500;
    private const int StepsPerSeed = 60;

    /// <summary>The strategy of one test.</summary>
    public enum Schedule
    {
        /// <summary>Each value starts at its admission.</summary>
        Parallel,

        /// <summary>One value runs at a time, and the others wait in sequence.</summary>
        Queue,

        /// <summary>A new value cancels the value that runs.</summary>
        SwitchLatest,

        /// <summary>ParallelWithLimit with a limit of one.</summary>
        ParallelWithLimitOfOne,

        /// <summary>ParallelWithLimit with a limit of three.</summary>
        ParallelWithLimitOfThree,

        /// <summary>A value that comes while a value runs ends as canceled.</summary>
        DropWhileRunning,

        /// <summary>One value runs at a time, and a new value replaces the value that waits.</summary>
        QueueLatest
    }

    [Test]
    [Arguments(Schedule.Parallel)]
    [Arguments(Schedule.Queue)]
    [Arguments(Schedule.SwitchLatest)]
    [Arguments(Schedule.ParallelWithLimitOfOne)]
    [Arguments(Schedule.ParallelWithLimitOfThree)]
    [Arguments(Schedule.DropWhileRunning)]
    [Arguments(Schedule.QueueLatest)]
    public async Task ThePipelineAgreesWithTheModel(Schedule schedule)
    {
        int failedSeeds = 0;
        string? firstDifference = null;

        for (int seed = 0; seed < Seeds; seed++)
        {
            string? difference = new Run(schedule: schedule, seed: seed).Difference();

            if (difference is null)
            {
                continue;
            }

            failedSeeds++;
            firstDifference ??= $"seed {seed}: {difference}";
        }

        await Assert.That(failedSeeds).IsEqualTo(0).Because(firstDifference ?? string.Empty);
    }

    // One pipeline, one model, and one sequence of random steps.
    private sealed class Run(in Schedule schedule, in int seed)
    {
        private readonly Schedule schedule = schedule;
        private readonly Random random = new(Seed: seed);
        private readonly int testThread = Environment.CurrentManagedThreadId;

        private readonly StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        private readonly StreamSink<int> resultsStreamSink = Stream.CreateSink<int>();
        private readonly StreamSink<Exception> errorsStreamSink = Stream.CreateSink<Exception>();
        private readonly StreamSink<UnitInternal> cancelAllStreamSink = Stream.CreateSink<UnitInternal>();

        private readonly StreamSink<IReadOnlyCollection<int>> cancelMatchingStreamSink =
            Stream.CreateSink<IReadOnlyCollection<int>>();

        // What the pipeline did.
        private readonly List<int> starts = [];
        private readonly List<string> received = [];
        private readonly Dictionary<int, TaskCompletionSource<int>> gates = [];
        private readonly Dictionary<int, Task<int>> tasks = [];

        // What the model expects. The tracked items are in the sequence of the admissions.
        private readonly List<(int Value, bool Running)> modelTracked = [];
        private readonly List<int> modelStarts = [];
        private readonly List<string> modelReceived = [];
        private readonly Dictionary<int, string> modelTasks = [];

        private readonly List<string> steps = [];
        private int serial;
        private bool offTheTestThread;

        private int Limit =>
            this.schedule switch
            {
                Schedule.Queue
                    or Schedule.ParallelWithLimitOfOne
                    or Schedule.DropWhileRunning
                    or Schedule.QueueLatest => 1,
                Schedule.ParallelWithLimitOfThree => 3,
                _ => int.MaxValue
            };

        private int RunningCount => this.modelTracked.Count(static t => t.Running);

        public string? Difference()
        {
            IListener resultsListener = this.resultsStreamSink.Listen(r => this.received.Add("r" + r));
            IListener errorsListener = this.errorsStreamSink.Listen(e => this.received.Add("e" + e.Message));

            AsyncMapStatus<int, int> status =
                this.sourceStreamSink.MapAsyncImpl(
                    results: this.resultsStreamSink,
                    errors: this.errorsStreamSink,
                    handleException: TestUtil.Unexpected,
                    createDeliveryException: TestDeliveryException.Create,
                    createEndNotRecordedException: TestEndNotRecordedException.Create,
                    operation: this.Operation,
                    strategy: this.Strategy(),
                    inputConverter: static _ => string.Empty,
                    cancelAllStream: this.cancelAllStreamSink,
                    cancelMatchingStream: this.cancelMatchingStreamSink);

            string? difference = null;

            for (int step = 0; step < StepsPerSeed && difference is null; step++)
            {
                this.Step(status);
                difference = this.Compare(status);
            }

            // A disposal cancels each tracked item, thus each Task ends.
            status.Dispose();
            this.steps.Add("dispose");
            this.CancelInTheModel([.. this.modelTracked.Select(static t => t.Value)]);
            difference ??= this.Compare(status);

            resultsListener.Dispose();
            errorsListener.Dispose();

            return difference;
        }

        private AsyncConcurrencyStrategyBase<string> Strategy() =>
            this.schedule switch
            {
                Schedule.Parallel => AsyncConcurrencyStrategyFactory.Parallel(string.Empty),
                Schedule.Queue => AsyncConcurrencyStrategyFactory.Queue<string>(),
                Schedule.SwitchLatest => AsyncConcurrencyStrategyFactory.SwitchLatest<string>(),
                Schedule.ParallelWithLimitOfOne or Schedule.ParallelWithLimitOfThree =>
                    AsyncConcurrencyStrategyFactory.ParallelWithLimit<string>(this.Limit),
                Schedule.DropWhileRunning => AsyncConcurrencyStrategyFactory.DropWhileRunning<string>(),
                Schedule.QueueLatest => AsyncConcurrencyStrategyFactory.QueueLatest<string>(),
                _ => throw new InvalidOperationException(message: $"The model has no schedule {this.schedule}.")
            };

        private async Task<MapAsyncResult<int>> Operation(
            int input,
            ResultFactory<int> resultFactory,
            CancellationToken token)
        {
            this.offTheTestThread |= Environment.CurrentManagedThreadId != this.testThread;
            this.starts.Add(input);

            TaskCompletionSource<int> gate = new();
            this.gates.Add(key: input, value: gate);

            // ReSharper disable once UseAwaitUsing - CancellationTokenRegistration is only
            // IAsyncDisposable from .NET Core 3.0, and this compiles for net472 as well.
            using CancellationTokenRegistration registration = token.Register(() => gate.TrySetCanceled(token));

            int result = await gate.Task.ConfigureAwait(false);

            return resultFactory.FromValue(result);
        }

        private void Step(AsyncMapStatus<int, int> status)
        {
            int[] running = [.. this.modelTracked.Where(static t => t.Running).Select(static t => t.Value)];
            int drawn = this.random.Next(100);

            // With no tracked value, a step sends a value.
            int kind = this.modelTracked.Count == 0 ? 0 : drawn;

            switch (kind)
            {
                case < 45:
                    this.SendStep(status);

                    break;
                case < 80 when running.Length > 0:
                    this.EndStep(running);

                    break;
                case < 95:
                    this.CancelStep();

                    break;
                default:
                    this.CancelAllStep();

                    break;
            }
        }

        private void SendStep(AsyncMapStatus<int, int> status)
        {
            int value = ++this.serial;

            // Half of the values come through Execute, thus the Task of each one has a test.
            if (this.random.Next(2) == 0)
            {
                this.steps.Add($"execute {value}");
                this.modelTasks.Add(key: value, value: "pending");
                this.tasks.Add(key: value, value: status.Execute(value));
            }
            else
            {
                this.steps.Add($"send {value}");
                this.sourceStreamSink.Send(value);
            }

            this.AdmitInTheModel(value);
        }

        // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array that the one caller gives.
        private void EndStep(int[] running)
        {
            int value = running[this.random.Next(running.Length)];
            bool fails = this.random.Next(4) == 0;

            this.steps.Add(fails ? $"fail {value}" : $"end {value}");
            this.EndInTheModel(value: value, fails: fails);

            if (fails)
            {
                this.gates[value].SetException(new InvalidOperationException(message: value.ToString()));
            }
            else
            {
                this.gates[value].SetResult(value * 10);
            }
        }

        private void CancelStep()
        {
            // A value that the pipeline tracks, and sometimes one that it does not track.
            List<int> values =
            [
                .. this.modelTracked.Select(static t => t.Value).Where(_ => this.random.Next(3) == 0),
                this.random.Next(minValue: 1, maxValue: this.serial + 2)
            ];

            this.steps.Add($"cancel {string.Join(separator: ",", values: values)}");
            this.cancelMatchingStreamSink.Send(values);
            this.CancelInTheModel(values);
        }

        private void CancelAllStep()
        {
            this.steps.Add("cancel all");
            this.cancelAllStreamSink.Send(UnitInternal.Value);
            this.CancelInTheModel([.. this.modelTracked.Select(static t => t.Value)]);
        }

        private void AdmitInTheModel(int value)
        {
            switch (this.schedule)
            {
                case Schedule.SwitchLatest:
                    this.CancelInTheModel(
                        [.. this.modelTracked.Where(static t => t.Running).Select(static t => t.Value)]);

                    this.StartInTheModel(value);

                    return;
                case Schedule.DropWhileRunning:
                    if (this.RunningCount == 0)
                    {
                        this.StartInTheModel(value);
                    }
                    else
                    {
                        this.SetTheTaskInTheModel(value: value, outcome: "canceled");
                    }

                    return;
                case Schedule.QueueLatest:
                    // QueueLatest cancels each value that waits, and then queues as Queue does.
                    this.CancelInTheModel(
                        [.. this.modelTracked.Where(static t => !t.Running).Select(static t => t.Value)]);

                    this.StartOrQueueInTheModel(value);

                    return;
                case Schedule.Parallel:
                case Schedule.Queue:
                case Schedule.ParallelWithLimitOfOne:
                case Schedule.ParallelWithLimitOfThree:
                    this.StartOrQueueInTheModel(value);

                    return;
                default:
                    throw new InvalidOperationException(message: $"The model has no schedule {this.schedule}.");
            }
        }

        // A value starts below the limit, and waits at the limit.
        private void StartOrQueueInTheModel(int value)
        {
            if (this.RunningCount < this.Limit)
            {
                this.StartInTheModel(value);
            }
            else
            {
                this.modelTracked.Add((value, false));
            }
        }

        private void StartInTheModel(int value)
        {
            int position = this.modelTracked.FindIndex(t => t.Value == value);

            if (position < 0)
            {
                this.modelTracked.Add((value, true));
            }
            else
            {
                this.modelTracked[position] = (value, true);
            }

            this.modelStarts.Add(value);
        }

        private void EndInTheModel(int value, bool fails)
        {
            this.modelTracked.RemoveAll(t => t.Value == value);

            string outcome = fails ? "e" + value : "r" + value * 10;

            this.modelReceived.Add(outcome);
            this.SetTheTaskInTheModel(value: value, outcome: outcome);
            this.FillInTheModel();
        }

        private void CancelInTheModel(IEnumerable<int> values)
        {
            foreach (int value in values.Where(v => this.modelTracked.Exists(t => t.Value == v)))
            {
                this.modelTracked.RemoveAll(t => t.Value == value);
                this.SetTheTaskInTheModel(value: value, outcome: "canceled");
            }

            this.FillInTheModel();
        }

        // The items that start because an end freed a slot.
        private void FillInTheModel()
        {
            while (this.RunningCount < this.Limit)
            {
                int next = this.modelTracked.FindIndex(static t => !t.Running);

                if (next < 0)
                {
                    return;
                }

                this.StartInTheModel(this.modelTracked[next].Value);
            }
        }

        private void SetTheTaskInTheModel(int value, string outcome)
        {
            if (this.modelTasks.ContainsKey(value))
            {
                this.modelTasks[value] = outcome;
            }
        }

        private string? Compare(AsyncMapStatus<int> status)
        {
            string? difference = null;

            if (this.offTheTestThread)
            {
                difference = "an operation started on a thread that is not the thread of the test";
            }
            else if (!this.starts.SequenceEqual(this.modelStarts))
            {
                difference = $"starts [{Join(this.starts)}], model [{Join(this.modelStarts)}]";
            }
            else if (!this.received.SequenceEqual(this.modelReceived))
            {
                difference = $"received [{Join(this.received)}], model [{Join(this.modelReceived)}]";
            }
            else
            {
                string items =
                    Join(
                        status.Items.Sample()
                            .OrderBy(static i => i.Value)
                            .Select(static i => i.Value + ":" + i.Status));

                string modelItems =
                    Join(
                        this.modelTracked
                            .OrderBy(static t => t.Value)
                            .Select(static t => t.Value + ":" + (t.Running ? "Running" : "Queued")));

                if (items != modelItems)
                {
                    difference = $"items [{items}], model [{modelItems}]";
                }
            }

            // Each Task has its read, thus no faulted Task stays unobserved.
            foreach (KeyValuePair<int, Task<int>> pair in this.tasks)
            {
                string outcome = OutcomeOf(pair.Value);

                if (difference is null && outcome != this.modelTasks[pair.Key])
                {
                    difference = $"the Task of {pair.Key} is {outcome}, model {this.modelTasks[pair.Key]}";
                }
            }

            return difference is null
                ? null
                : $"{difference}, after [{Join(this.steps.Skip(Math.Max(val1: 0, val2: this.steps.Count - 12)))}]";
        }

        private static string OutcomeOf(Task<int> task) =>
            task.Status switch
            {
                TaskStatus.RanToCompletion => "r" + task.Result,
                TaskStatus.Faulted => "e" + task.Exception?.InnerException?.Message,
                TaskStatus.Canceled => "canceled",
                _ => "pending"
            };

        private static string Join<T>(IEnumerable<T> values) => string.Join(separator: " ", values: values);
    }
}
