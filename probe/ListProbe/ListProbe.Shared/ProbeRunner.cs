using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

namespace ListProbe;

/// <summary>
///     Runs the 12 actions on the UI thread, each on the left box and on the right
///     box, prints a line for each step, and writes the summary.
/// </summary>
/// <remarks>
///     A step passes on the left where the events are the expected ones, the copy of
///     the rows that the events give is the list, no error occurred, the box made at
///     most the containers of the step, and the selection, the focus, and the typed
///     text stayed where the step expects that. On the right, the old binding, a
///     step passes where no error occurred. Its numbers are for the comparison.
/// </remarks>
public sealed class ProbeRunner(IProbeHost host, TimeSpan? limit = null, bool checksFocus = true)
{
    /// <summary>
    ///     The longest run before the watchdog writes the summary and exits with 3. A
    ///     headless run of Avalonia took 11 seconds here, and a WPF run shows each step
    ///     on screen. Thus, 10 minutes is far more than 3 times a run.
    /// </summary>
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromMinutes(10);

    // The actions that also run on the control, a plain observable collection with the same operations.
    private static readonly int[] ControlActions = [1, 3, 5, 9];

    private readonly TimeSpan limit = limit ?? DefaultLimit;

    private static readonly int[] TableSizes = [200, 10_000];
    private static readonly int[] TableBursts = [1, 8, 32, 64, 128, 256, 512];

    public async Task<int> RunAsync(string summaryPath)
    {
        Allocation.Start();
        ProbeReport report = new();
        ManualResetEventSlim finished = new();

        // A thread of its own, thus a UI thread that hangs cannot stop it.
        Thread watchdog = new(() =>
        {
            if (finished.Wait(this.limit))
            {
                return;
            }

            string line = $"TIMEOUT after {this.limit.TotalMinutes:0.##} min";
            report.Line(line);

            try
            {
                report.Write(summaryPath, host.Name, line);
            }
            finally
            {
                Environment.Exit(3);
            }
        })
        {
            IsBackground = true,
            Name = "ListProbe watchdog"
        };

        watchdog.Start();

        try
        {
            return await this.RunAllAsync(summaryPath, report);
        }
        finally
        {
            finished.Set();
        }
    }

    private async Task<int> RunAllAsync(string summaryPath, ProbeReport report)
    {
        SynchronizationContext context =
            SynchronizationContext.Current ?? throw new InvalidOperationException("Run the probe on the UI thread.");

        JobMeter meter = new(context);
        BindableFactory factory = new(new SynchronizationContextBindingScheduler(meter));
        report.Line($"ListProbe on {host.Name}, {host.RowsOnScreen} rows on screen, bytes per thread: {Allocation.IsPerThread}");
        report.Groups =
            "Check groups: events, mirror, containers, and selection run; the scroll offset is recorded; focus and typed "
            + (checksFocus ? "text run" : "text do not run (--no-focus)");

        report.Line(report.Groups);

        foreach (ProbeAction action in ProbeActions.All)
        {
            report.Line($"== Action {action.Number}: {action.Name}");

            foreach (ProbePart part in action.Parts)
            {
                foreach (Side side in SidesOf(action))
                {
                    try
                    {
                        await this.RunPartAsync(action, part, side, factory, meter, report);
                    }
                    catch (Exception e) when (side is Side.Control or Side.ControlReset or Side.Keep)
                    {
                        report.Control($"A{action.Number} {side} {part.Name}", "threw " + e, string.Empty);
                        host.Unbind();
                    }
                    catch (Exception e)
                    {
                        report.Result($"A{action.Number} {side} {part.Name}", "threw " + e, string.Empty);
                        host.Unbind();
                    }
                }
            }
        }

        try
        {
            await this.RunValidationAsync(factory, meter, report);
        }
        catch (Exception e)
        {
            report.Result("V steps", "threw " + e, string.Empty);
            host.UnbindValidation();
        }

        await this.RunTableAsync(report);
        report.Write(summaryPath, host.Name);
        report.Line($"passed {report.Passed}, failed {report.Failed}; summary in {summaryPath}");

        return report.Failed == 0 ? 0 : 1;
    }

    private async Task RunPartAsync(
        ProbeAction action,
        ProbePart part,
        Side side,
        IBindableFactory factory,
        JobMeter meter,
        ProbeReport report)
    {
        using Scenario scenario = new(factory, part.Rows, part.Shape, keepsSelection: side == Side.Keep);
        scenario.KeepOnly(side);
        ControlCollection? control = null;

        if (side is Side.Control or Side.ControlReset)
        {
            control = new ControlCollection(scenario.Rows, resetsEachChange: side == Side.ControlReset);
            scenario.Rows.CollectionChanged += (_, e) => control.Apply(e, scenario.Rows);
            host.BindControl(scenario, control);
        }
        else
        {
            host.Bind(side, scenario);
        }

        await host.IdleAsync();
        host.ScrollToIndex(side, part.FirstIndex);
        await host.IdleAsync();

        int number = 0;

        foreach (ProbeStep step in part.Steps)
        {
            number++;
            IReadOnlyList<RowViewModel> items = scenario.RowsList.ItemsCell.Sample();
            int firstIndex = host.FirstVisibleItem(side) is RowViewModel first ? IndexOf(items, first) : part.FirstIndex;
            ProbeContext context = new(host, side, scenario, meter, firstIndex);
            string typed = "typed " + number.ToString(CultureInfo.InvariantCulture);

            if (part.Prepares && items.Count > firstIndex + 10)
            {
                context.Selected = items[firstIndex + 5];
                host.Select(side, context.Selected);
                await host.IdleAsync();
                // A locked desktop gives no window the focus, thus --no-focus leaves out the text box, the
                // typing, and the checks of the two.
                if (checksFocus)
                {
                    context.Typed = items[firstIndex + 10];

                    if (!host.TypeInto(side, context.Typed, typed))
                    {
                        context.Notes.Add("could not type");
                    }

                    await host.IdleAsync();
                }
            }

            // The copy follows the bindable list on each side that has one. On a control, the copy comes before
            // the control in the handlers, thus a copy that throws stops the control.
            if (side != Side.Right)
            {
                scenario.StartMirror();
            }

            scenario.Log.Clear();
            host.ResetContainers();
            meter.Reset();
            int errors = host.Errors;
            double offsetBefore = host.ScrollOffset(side);
            object? firstBefore = host.FirstVisibleItem(side);
            long bytesBefore = Allocation.Now();
            Stopwatch stopwatch = Stopwatch.StartNew();

            // On the side that keeps the selection: each write of the selected item into the graph, and each
            // SelectionChanged of the box with the job that it came in. Two changes in one job show no flash.
            List<string> keepLog = [];
            using IListener? editsListener = side == Side.Keep
                ? scenario.SelectedEditsStreamSink.Listen(edit => keepLog.Add($"write {edit?.ToString() ?? "null"}"))
                : null;

            host.SelectionChangedHook = side == Side.Keep
                ? item => keepLog.Add($"SelectionChanged to {item?.ToString() ?? "null"} in job {meter.Jobs + 1}")
                : null;

            EventCheck check = await step.Act(context);
            await host.IdleAsync();

            stopwatch.Stop();
            long windowBytes = Allocation.Now() - bytesBefore;
            (int made, int prepared) = host.Containers(side);
            bool selectionKept = context.Selected == null || ReferenceEquals(host.SelectedItem(side), context.Selected);
            bool focusKept = context.Typed == null || ReferenceEquals(host.FocusedItem(), context.Typed);
            bool textKept = context.Typed == null || host.TextOf(side, context.Typed) == typed;
            List<string> events = [.. scenario.Log.Where(static entry => entry != "Value")];
            int values = scenario.Log.Count(static entry => entry == "Value");

            string numbers =
                $"events [{Shorten(events)}]{(side == Side.Right ? $" values {values}" : string.Empty)}; containers made {made}, "
                + $"reused {Math.Max(0, prepared - made)}; jobs {meter.Jobs}, {meter.Bytes} B, "
                + $"{meter.Time.TotalMilliseconds:0.000} ms (longest {meter.LongestJob.TotalMilliseconds:0.000} ms); "
                + $"until idle {windowBytes} B, {stopwatch.Elapsed.TotalMilliseconds:0.0} ms; selection "
                + $"{Kept(selectionKept)}, {(checksFocus ? $"focus {Kept(focusKept)}, text {Kept(textKept)}" : "focus not checked")}; "
                + $"offset {offsetBefore:0.#} -> "
                + $"{host.ScrollOffset(side):0.#}, first row {firstBefore} -> {host.FirstVisibleItem(side)}"
                + $"; selection changes {host.SelectionChanges(side)}"
                + (side == Side.Keep
                    ? $"; the cell holds {scenario.SelectedCell.Sample()?.ToString() ?? "null"}; [{string.Join(", ", keepLog)}]"
                    : string.Empty)
                + (context.Notes.Count == 0 ? string.Empty : "; " + string.Join("; ", context.Notes));

            string? failure = host.Errors != errors ? "error: " + host.LastError : null;

            if (failure == null && side != Side.Right)
            {
                failure = check(events)
                    ?? (side == Side.Left && scenario.Disagreements != 0
                        ? $"{scenario.Disagreements} events where the copy was not the list"
                        : null)
                    ?? (side == Side.Left && !scenario.Mirror.SequenceEqual(scenario.Rows)
                        ? "the copy is not the list after the step"
                        : null)
                    ?? (control != null && !control.SequenceEqual(scenario.Rows) ? "the control is not the list" : null)
                    ?? (made > step.MostMade ? $"made {made} containers, more than {step.MostMade}" : null)
                    ?? (step.MostPrepared >= 0 && prepared > step.MostPrepared ? $"prepared {prepared} containers" : null)
                    ?? (step.KeepsSelection && !selectionKept ? "the selection was lost" : null)
                    ?? (side == Side.Keep && context.Selected != null && !ReferenceEquals(scenario.SelectedCell.Sample(), context.Selected)
                        ? "the cell lost the selection"
                        : null)
                    ?? (checksFocus && step.KeepsFocus && !focusKept ? "the focus was lost" : null)
                    ?? (checksFocus && step.KeepsText && !textKept ? "the typed text was lost" : null);
            }

            if (control != null || side == Side.Keep)
            {
                report.Control($"A{action.Number} {side} {part.Name}, {step.Name}", failure, numbers);
            }
            else
            {
                report.Result($"A{action.Number} {side} {part.Name}, {step.Name}", failure, numbers);
            }
        }

        host.Unbind();
        await host.IdleAsync();
    }

    // The V steps: two validated values in two text boxes, with the errors that the platform shows. They need no
    // focus, thus they also run with --no-focus.
    private async Task RunValidationAsync(IBindableFactory factory, JobMeter meter, ProbeReport report)
    {
        report.Line("== V: validated values (G110) in text boxes with the default error template");
        using ValidationScenario scenario = new(factory);
        host.BindValidation(scenario.A, scenario.B);
        await host.IdleAsync();
        int threadId = Environment.CurrentManagedThreadId;
        bool offTheBindingThread = false;
        scenario.A.PropertyChanged += (_, _) => offTheBindingThread |= Environment.CurrentManagedThreadId != threadId;
        scenario.A.ErrorsChanged += (_, _) => offTheBindingThread |= Environment.CurrentManagedThreadId != threadId;

        // V1: a wrong value stays in the graph and in the box, and only the box of A shows its error.
        string numbers = await this.WriteAsync(field: 0, text: "ab", meter);
        List<string> v1Log = [.. scenario.ALog];
        report.Result(
            "V1 a wrong value",
            Expect(!numbers.Contains("; error: "), "the platform reported an error")
            ?? Expect(scenario.ACellSink.Sample() == "ab", $"the cell of A holds {scenario.ACellSink.Sample()}")
            ?? Expect(host.FieldText(0) == "ab", $"box A shows {host.FieldText(0)}")
            ?? Expect(host.FieldHasError(0), "box A shows no error")
            ?? Expect(host.FieldErrors(0).Contains(ValidationScenario.TooShort), $"box A shows [{string.Join(", ", host.FieldErrors(0))}]")
            ?? Expect(!host.FieldHasError(1), "box B shows an error"),
            $"{numbers}; errors of A [{string.Join(", ", host.FieldErrors(0))}]; events of A [{string.Join(", ", v1Log)}]");

        // V2: a correct value removes the error.
        numbers = await this.WriteAsync(field: 0, text: "abc", meter);
        report.Result(
            "V2 the error goes",
            Expect(!numbers.Contains("; error: "), "the platform reported an error")
            ?? Expect(scenario.ACellSink.Sample() == "abc", $"the cell of A holds {scenario.ACellSink.Sample()}")
            ?? Expect(host.FieldText(0) == "abc", $"box A shows {host.FieldText(0)}")
            ?? Expect(!host.FieldHasError(0), $"box A still shows [{string.Join(", ", host.FieldErrors(0))}]"),
            numbers);

        // V3: the rule over two fields puts its error on B only. A change of A that ends it raises no ErrorsChanged of A.
        numbers = await this.WriteAsync(field: 1, text: host.FieldText(0), meter);
        string? equal =
            Expect(host.FieldHasError(1), "box B shows no error")
            ?? Expect(host.FieldErrors(1).Contains(ValidationScenario.MustDiffer), $"box B shows [{string.Join(", ", host.FieldErrors(1))}]")
            ?? Expect(!host.FieldHasError(0), $"box A shows [{string.Join(", ", host.FieldErrors(0))}]");

        int errorsChangedOfA = scenario.ALog.Count(static entry => entry.StartsWith("ErrorsChanged", StringComparison.Ordinal));
        string differ = await this.WriteAsync(field: 0, text: "abcd", meter);
        int errorsChangedOfAWhenTheyDiffer =
            scenario.ALog.Count(static entry => entry.StartsWith("ErrorsChanged", StringComparison.Ordinal)) - errorsChangedOfA;

        report.Result(
            "V3 a rule over two fields",
            Expect(!numbers.Contains("; error: ") && !differ.Contains("; error: "), "the platform reported an error")
            ?? equal
            ?? Expect(!host.FieldHasError(1), $"box B still shows [{string.Join(", ", host.FieldErrors(1))}]")
            ?? Expect(!host.FieldHasError(0), "box A shows an error")
            ?? Expect(errorsChangedOfAWhenTheyDiffer == 0, $"A raised {errorsChangedOfAWhenTheyDiffer} ErrorsChanged"),
            $"B equal to A: {numbers}; A changed: {differ}");

        // V4: in V1, the value came before its errors, on the binding thread.
        int value = v1Log.FindIndex(static entry => entry.StartsWith("Value", StringComparison.Ordinal));
        int errors = v1Log.FindIndex(static entry => entry.StartsWith("ErrorsChanged", StringComparison.Ordinal));
        report.Result(
            "V4 the value before its errors",
            Expect(value >= 0 && errors >= 0, "V1 lacks the PropertyChanged or the ErrorsChanged of A")
            ?? Expect(value < errors, "the errors came first")
            ?? Expect(!offTheBindingThread, "an event of A came on a different thread"),
            $"events of A in V1 [{string.Join(", ", v1Log)}]");

        host.UnbindValidation();
        await host.IdleAsync();
    }

    private async Task<string> WriteAsync(int field, string text, JobMeter meter)
    {
        meter.Reset();
        int errors = host.Errors;
        host.WriteField(field, text);
        await host.IdleAsync();

        return $"jobs {meter.Jobs}, {meter.Bytes} B, {meter.Time.TotalMilliseconds:0.000} ms"
            + (host.Errors != errors ? "; error: " + host.LastError : string.Empty);
    }

    private static string? Expect(bool condition, string failure) => condition ? null : failure;

    // Action 12: the time and the bytes of k single adds against one reset, at 200 and 10,000 rows.
    private async Task RunTableAsync(ProbeReport report)
    {
        report.Line("== Action 12: k single adds against one reset (UI thread until idle; the limit of the list is 64)");
        report.Line("rows      k   adds ms    adds B    made   reset ms   reset B   made");
        int errors = host.Errors;

        foreach (int size in TableSizes)
        {
            foreach (int burst in TableBursts)
            {
                (double addsTime, long addsBytes, int addsMade) = await this.MeasureAsync(size, burst, reset: false);
                (double resetTime, long resetBytes, int resetMade) = await this.MeasureAsync(size, burst, reset: true);

                report.Line(
                    $"{size,6} {burst,5} {addsTime,9:0.00} {addsBytes,9} {addsMade,6} {resetTime,10:0.00} {resetBytes,9} {resetMade,6}");
            }
        }

        report.Result("A12 table", host.Errors != errors ? "error: " + host.LastError : null, "see the table above");
    }

    private async Task<(double Time, long Bytes, int Made)> MeasureAsync(int size, int burst, bool reset)
    {
        ProbeList list = new(Enumerable.Range(start: 1, count: size).Select(static key => (object)new RowViewModel(key)));
        host.BindPlain(Side.Left, list);
        await host.IdleAsync();
        host.ScrollToIndex(Side.Left, 0);
        await host.IdleAsync();
        host.ResetContainers();
        List<object> added = [.. Enumerable.Range(start: size + 1, count: burst).Select(static key => (object)new RowViewModel(key))];
        long before = Allocation.Now();
        Stopwatch stopwatch = Stopwatch.StartNew();

        if (reset)
        {
            list.InsertWithReset(index: 0, added);
        }
        else
        {
            list.InsertWithEvents(index: 0, added);
        }

        await host.IdleAsync();
        stopwatch.Stop();
        long bytes = Allocation.Now() - before;
        (int made, _) = host.Containers(Side.Left);
        host.Unbind();
        await host.IdleAsync();

        return (stopwatch.Elapsed.TotalMilliseconds, bytes, made);
    }

    /// <summary>The limit of the watchdog: --timeout-minutes=N, or <see cref="DefaultLimit" />.</summary>
    public static TimeSpan LimitFrom(IEnumerable<string> args)
    {
        const string prefix = "--timeout-minutes=";

        foreach (string argument in args)
        {
            if (argument.StartsWith(prefix, StringComparison.Ordinal)
                && double.TryParse(argument.Substring(prefix.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out double minutes)
                && minutes > 0)
            {
                return TimeSpan.FromMinutes(minutes);
            }
        }

        return DefaultLimit;
    }

    /// <summary>False with --no-focus: the probe types nothing and checks no focus and no typed text.</summary>
    public static bool ChecksFocusFrom(IEnumerable<string> args) => !args.Contains("--no-focus");

    /// <summary>The first argument that is not an option: the path of the summary, or null.</summary>
    public static string? PathFrom(IEnumerable<string> args) =>
        args.FirstOrDefault(static argument => !argument.StartsWith("--", StringComparison.Ordinal));

    private static IEnumerable<Side> SidesOf(ProbeAction action)
    {
        yield return Side.Left;
        yield return Side.Right;

        if (ControlActions.Contains(action.Number))
        {
            yield return Side.Control;
        }

        if (action.Number == 3)
        {
            yield return Side.ControlReset;
        }

        if (action.Number is 3 or 5)
        {
            yield return Side.Keep;
        }
    }

    private static int IndexOf(IReadOnlyList<RowViewModel> items, RowViewModel row)
    {
        for (int index = 0; index < items.Count; index++)
        {
            if (ReferenceEquals(items[index], row))
            {
                return index;
            }
        }

        return 0;
    }

    private static string Kept(bool kept) => kept ? "kept" : "LOST";

    private static string Shorten(List<string> events) =>
        events.Count <= 6 ? string.Join(", ", events) : $"{string.Join(", ", events.Take(4))}, ... ({events.Count} events)";
}
