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
public sealed class ProbeRunner(IProbeHost host)
{
    private static readonly int[] TableSizes = [200, 10_000];
    private static readonly int[] TableBursts = [1, 8, 32, 64, 128];

    public async Task<int> RunAsync(string summaryPath)
    {
        Allocation.Start();
        ProbeReport report = new();
        SynchronizationContext context =
            SynchronizationContext.Current ?? throw new InvalidOperationException("Run the probe on the UI thread.");

        JobMeter meter = new(context);
        BindableFactory factory = new(new SynchronizationContextBindingScheduler(meter));
        report.Line($"ListProbe on {host.Name}, {host.RowsOnScreen} rows on screen, bytes per thread: {Allocation.IsPerThread}");

        foreach (ProbeAction action in ProbeActions.All)
        {
            report.Line($"== Action {action.Number}: {action.Name}");

            foreach (ProbePart part in action.Parts)
            {
                foreach (Side side in new[] { Side.Left, Side.Right })
                {
                    try
                    {
                        await this.RunPartAsync(action, part, side, factory, meter, report);
                    }
                    catch (Exception e)
                    {
                        report.Result($"A{action.Number} {side} {part.Name}", "threw " + e, string.Empty);
                        host.Unbind();
                    }
                }
            }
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
        using Scenario scenario = new(factory, part.Rows, part.Shape);
        scenario.KeepOnly(side);
        host.Bind(side, scenario);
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
                context.Typed = items[firstIndex + 10];

                if (!host.TypeInto(side, context.Typed, typed))
                {
                    context.Notes.Add("could not type");
                }

                await host.IdleAsync();
            }

            if (side == Side.Left)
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
                + $"{Kept(selectionKept)}, focus {Kept(focusKept)}, text {Kept(textKept)}; offset {offsetBefore:0.#} -> "
                + $"{host.ScrollOffset(side):0.#}, first row {firstBefore} -> {host.FirstVisibleItem(side)}"
                + (context.Notes.Count == 0 ? string.Empty : "; " + string.Join("; ", context.Notes));

            string? failure = host.Errors != errors ? "error: " + host.LastError : null;

            if (failure == null && side == Side.Left)
            {
                failure = check(events)
                    ?? (scenario.Disagreements != 0 ? $"{scenario.Disagreements} events where the copy was not the list" : null)
                    ?? (!scenario.Mirror.SequenceEqual(scenario.Rows) ? "the copy is not the list after the step" : null)
                    ?? (made > step.MostMade ? $"made {made} containers, more than {step.MostMade}" : null)
                    ?? (step.MostPrepared >= 0 && prepared > step.MostPrepared ? $"prepared {prepared} containers" : null)
                    ?? (step.KeepsSelection && !selectionKept ? "the selection was lost" : null)
                    ?? (step.KeepsFocus && !focusKept ? "the focus was lost" : null)
                    ?? (step.KeepsText && !textKept ? "the typed text was lost" : null);
            }

            report.Result($"A{action.Number} {side} {part.Name}, {step.Name}", failure, numbers);
        }

        host.Unbind();
        await host.IdleAsync();
    }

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
