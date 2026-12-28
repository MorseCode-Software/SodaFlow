using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow;

namespace ListProbe;

/// <summary>What a step expects of the events of the left list: null, or the reason that it failed.</summary>
public delegate string? EventCheck(IReadOnlyList<string> events);

/// <summary>What a step knows when it acts.</summary>
public sealed class ProbeContext(IProbeHost host, Side side, Scenario scenario, JobMeter meter, int firstIndex)
{
    public IProbeHost Host { get; } = host;

    public Side Side { get; } = side;

    public Scenario Scenario { get; } = scenario;

    public JobMeter Meter { get; } = meter;

    /// <summary>The index of the first row on screen when the step starts.</summary>
    public int FirstIndex { get; } = firstIndex;

    /// <summary>The row that the probe selected before the step, or null.</summary>
    public RowViewModel? Selected { get; set; }

    /// <summary>The row whose text box has the focus and the typed text, or null.</summary>
    public RowViewModel? Typed { get; set; }

    /// <summary>Notes that the step adds to its line.</summary>
    public List<string> Notes { get; } = [];

    public int Count => this.Scenario.RowsList.ItemsCell.Sample().Count;

    public RowViewModel Row(int index) => this.Scenario.RowAt(index);

    public int ScoreAt(int index) => this.Scenario.ScoreOf(this.Row(index).Key);
}

/// <summary>One edit of an action, with what the left list must show.</summary>
public sealed record ProbeStep(string Name, Func<ProbeContext, Task<EventCheck>> Act)
{
    public bool KeepsSelection { get; init; } = true;

    public bool KeepsFocus { get; init; } = true;

    public bool KeepsText { get; init; } = true;

    /// <summary>The most containers that the left box may make in the step.</summary>
    public int MostMade { get; init; } = 2;

    /// <summary>The most containers that the left box may prepare in the step, or -1 for no limit.</summary>
    public int MostPrepared { get; init; } = -1;
}

/// <summary>One scenario of an action: its rows, its view, its scroll position, and its steps.</summary>
public sealed class ProbePart(string name, int rows, ViewShape shape, int firstIndex, IReadOnlyList<ProbeStep> steps)
{
    public string Name { get; } = name;

    public int Rows { get; } = rows;

    public ViewShape Shape { get; } = shape;

    public int FirstIndex { get; } = firstIndex;

    public IReadOnlyList<ProbeStep> Steps { get; } = steps;

    /// <summary>False where the step selects and types nothing before it acts.</summary>
    public bool Prepares { get; init; } = true;
}

/// <summary>An action of section 6 of the design.</summary>
public sealed class ProbeAction(int number, string name, IReadOnlyList<ProbePart> parts)
{
    public int Number { get; } = number;

    public string Name { get; } = name;

    public IReadOnlyList<ProbePart> Parts { get; } = parts;
}

/// <summary>The actions 1 to 11. Action 12 is in <see cref="ProbeRunner" />, because it binds a plain list.</summary>
public static class ProbeActions
{
    private const int Rows = 200;
    private const int Large = 10_000;

    public static IReadOnlyList<ProbeAction> All { get; } =
    [
        new(
            number: 1,
            name: "Insert at the top, the middle, the end, and above the visible part",
            parts:
            [
                new(
                    "200 rows",
                    Rows,
                    ViewShape.Sorted,
                    firstIndex: 80,
                    [
                        Step("top", context => One(context, "Add 0 ", context.Scenario.Insert(5))),
                        Step(
                            "middle of the screen",
                            context => One(
                                context,
                                $"Add {context.FirstIndex + 20} ",
                                context.Scenario.Insert(context.ScoreAt(context.FirstIndex + 20) - 5))),
                        Step("end", context => One(context, $"Add {context.Count} ", context.Scenario.Insert(1_000_000))),
                        Step("above the screen", context => One(context, "Add 10 ", context.Scenario.Insert(context.ScoreAt(10) - 5)))
                    ]),
                new(
                    "10,000 rows",
                    Large,
                    ViewShape.Sorted,
                    firstIndex: 5_000,
                    [
                        Step(
                            "middle of the screen",
                            context => One(
                                context,
                                $"Add {context.FirstIndex + 20} ",
                                context.Scenario.Insert(context.ScoreAt(context.FirstIndex + 20) - 5)))
                    ])
            ]),
        new(
            number: 2,
            name: "Remove the selected row, a visible row, and a row off screen",
            parts:
            [
                new(
                    "200 rows",
                    Rows,
                    ViewShape.Sorted,
                    firstIndex: 80,
                    [
                        Step(
                            "the selected row",
                            context => Removal(context, context.Selected!)) with { KeepsSelection = false },
                        Step("a visible row", context => Removal(context, context.Row(context.FirstIndex + 15))),
                        Step("a row off screen", context => Removal(context, context.Row(context.Count - 5)))
                    ])
            ]),
        new(
            number: 3,
            name: "Move a visible row by one, a row from the screen to off screen, and the selected row",
            parts:
            [
                new(
                    "200 rows",
                    Rows,
                    ViewShape.Sorted,
                    firstIndex: 80,
                    [
                        Step("a visible row by one", context => Moving(context, context.FirstIndex + 15, context.FirstIndex + 16)),
                        Step(
                            "a row from the screen to off screen",
                            context => Moving(context, context.FirstIndex + 20, context.Count - 1)),
                        Step("the selected row", context => Moving(context, context.FirstIndex + 5, context.FirstIndex + 8))
                    ])
            ]),
        new(
            number: 4,
            name: "A state edit that moves nothing: no event and no container",
            parts:
            [
                new(
                    "200 rows",
                    Rows,
                    ViewShape.Sorted,
                    firstIndex: 80,
                    [
                        Step(
                            "a new name of a visible row",
                            context =>
                            {
                                context.Scenario.Rename(context.Row(context.FirstIndex + 12).Key, "renamed");

                                return None;
                            }) with { MostMade = 0, MostPrepared = 0 }
                    ])
            ]),
        new(
            number: 5,
            name: "A reset by a new sort order on 50 rows (moves), and on 10,000 rows (a reset)",
            parts:
            [
                new(
                    "50 rows",
                    50,
                    ViewShape.Ordered,
                    firstIndex: 0,
                    [
                        Step(
                            "descending",
                            context =>
                            {
                                context.Scenario.OrderCellSink.Send(Scenario.ByScoreDescending);

                                return Only("Move", most: 49);
                            }) with { KeepsFocus = false, KeepsText = false, MostMade = 50 }
                    ]),
                new(
                    "10,000 rows",
                    Large,
                    ViewShape.Ordered,
                    firstIndex: 0,
                    [
                        Step(
                            "descending",
                            context =>
                            {
                                context.Scenario.OrderCellSink.Send(Scenario.ByScoreDescending);

                                return Exactly("Reset");
                            }) with { KeepsSelection = false, KeepsFocus = false, KeepsText = false, MostMade = 50 }
                    ])
            ]),
        new(
            number: 6,
            name: "A filter change that removes and adds many rows (a diff, or a reset above 64)",
            parts:
            [
                new(
                    "200 rows",
                    Rows,
                    ViewShape.Filtered,
                    firstIndex: 40,
                    [
                        Step(
                            "modulus 7 to 5",
                            context =>
                            {
                                context.Scenario.ModulusCellSink.Send(5);

                                return DiffOrReset;
                            }) with { KeepsSelection = false, KeepsFocus = false, KeepsText = false, MostMade = 50 },
                        Step(
                            "modulus 5 to 3",
                            context =>
                            {
                                context.Scenario.ModulusCellSink.Send(3);

                                return DiffOrReset;
                            }) with { KeepsSelection = false, KeepsFocus = false, KeepsText = false, MostMade = 50 }
                    ])
            ]),
        new(
            number: 7,
            name: "Slice page turns: offset +1 (one removal and one insert) and offset +PageSize (a reset)",
            parts:
            [
                new(
                    "200 rows, a page of 50",
                    Rows,
                    ViewShape.Sliced,
                    firstIndex: 0,
                    [
                        Step(
                            "offset +1",
                            context =>
                            {
                                context.Scenario.OffsetCellSink.Send(1);

                                return Set("Remove 0 ", $"Add {Scenario.PageSize - 1} ");
                            }) with { KeepsSelection = true, KeepsFocus = true, KeepsText = true },
                        Step(
                            "offset +50",
                            context =>
                            {
                                context.Scenario.OffsetCellSink.Send(1 + Scenario.PageSize);

                                return Exactly("Reset");
                            }) with { KeepsSelection = false, KeepsFocus = false, KeepsText = false, MostMade = 50 }
                    ])
            ]),
        new(
            number: 8,
            name: "An insert just above a Take(50) window (one insert and one removal at the edge)",
            parts:
            [
                new(
                    "200 rows, the first 50",
                    Rows,
                    ViewShape.Taken,
                    firstIndex: 0,
                    [
                        Step(
                            "insert at the top",
                            context =>
                            {
                                int key = context.Scenario.Insert(5);

                                return Set($"Add 0 row {key}", "Remove ");
                            })
                    ])
            ]),
        new(
            number: 9,
            name: "A burst in one transaction of 10, 64, 65, and 200 changes (events, events, reset, reset)",
            parts:
            [
                new("200 rows", Rows, ViewShape.Sorted, firstIndex: 80, [Burst(10), Burst(64), Burst(65), Burst(200)])
            ]),
        new(
            number: 10,
            name: "100 quick transactions from a background thread (coalescing: no lost or doubled rows)",
            parts:
            [
                new(
                    "200 rows",
                    Rows,
                    ViewShape.Sorted,
                    firstIndex: 80,
                    [
                        new ProbeStep(
                            "100 inserts and moves",
                            async context =>
                            {
                                Random random = new(10);
                                int count = context.Count;
                                int[] keys = [.. Enumerable.Range(start: 0, count: 50).Select(index => context.Row(index).Key)];

                                await Task.Run(() =>
                                {
                                    for (int transaction = 0; transaction < 100; transaction++)
                                    {
                                        if (transaction % 2 == 0)
                                        {
                                            context.Scenario.Insert(random.Next(10 * count));
                                        }
                                        else
                                        {
                                            context.Scenario.SetScore(keys[transaction % keys.Length], random.Next(10 * count));
                                        }
                                    }
                                });

                                for (int wait = 0; wait < 50 && context.Host.ItemCount(context.Side) != count + 50; wait++)
                                {
                                    await context.Host.IdleAsync();
                                }

                                context.Notes.Add($"jobs {context.Meter.Jobs} for 100 transactions");

                                return events => context.Host.ItemCount(context.Side) == count + 50
                                    ? null
                                    : $"the box holds {context.Host.ItemCount(context.Side)} rows and not {count + 50}";
                            }) { KeepsSelection = false, KeepsFocus = false, KeepsText = false, MostMade = 50 }
                    ])
            ]),
        new(
            number: 11,
            name: "Dispose the list, then edit (no event); dispose the rows with the list bound (one reset)",
            parts:
            [
                new(
                    "the list",
                    Rows,
                    ViewShape.Sorted,
                    firstIndex: 80,
                    [
                        Step(
                            "dispose, then insert",
                            context =>
                            {
                                int held = context.Host.ItemCount(context.Side);

                                if (context.Side == Side.Left)
                                {
                                    context.Scenario.Rows.Dispose();
                                }
                                else
                                {
                                    context.Scenario.RowsValue.Dispose();
                                }

                                context.Scenario.Insert(5);

                                return Task.FromResult<EventCheck>(events =>
                                    events.Count != 0 ? "an event after the dispose"
                                    : context.Host.ItemCount(context.Side) != held ? "the box changed after the dispose"
                                    : null);
                            }) with { MostMade = 0 }
                    ]),
                new(
                    "the rows",
                    Rows,
                    ViewShape.Sorted,
                    firstIndex: 80,
                    [
                        Step(
                            "dispose the rows",
                            context =>
                            {
                                int jobsAtTheFirstEviction = -1;
                                bool heldAtTheEviction = false;
                                int jobsAtTheReset = -1;

                                context.Scenario.Evicted += row =>
                                {
                                    if (jobsAtTheFirstEviction < 0)
                                    {
                                        jobsAtTheFirstEviction = context.Meter.Jobs;
                                        heldAtTheEviction = context.Host.Holds(context.Side, row);
                                    }
                                };

                                context.Scenario.Rows.CollectionChanged += (_, _) => jobsAtTheReset = context.Meter.Jobs;
                                context.Scenario.RowsList.Dispose();

                                return Task.FromResult<EventCheck>(events =>
                                {
                                    context.Notes.Add(
                                        $"held at the eviction {heldAtTheEviction}, jobs between the eviction and the reset "
                                        + $"{jobsAtTheReset - jobsAtTheFirstEviction}");

                                    if (context.Host.ItemCount(context.Side) != 0)
                                    {
                                        return "the box still holds rows";
                                    }

                                    if (context.Side == Side.Right)
                                    {
                                        return null;
                                    }

                                    return events.SequenceEqual(["Reset"])
                                        ? jobsAtTheReset - jobsAtTheFirstEviction <= 1 ? null : "a row stayed for more than one job"
                                        : $"events {string.Join(", ", events)} and not one Reset";
                                });
                            }) with { KeepsSelection = false, KeepsFocus = false, KeepsText = false, MostMade = 0 }
                    ])
            ])
    ];

    private static Task<EventCheck> None => Task.FromResult<EventCheck>(events =>
        events.Count == 0 ? null : $"events {string.Join(", ", events)} and not none");

    private static Task<EventCheck> DiffOrReset => Task.FromResult<EventCheck>(events =>
        events.SequenceEqual(["Reset"])
        || (events.Count <= 64 && events.All(entry => entry.StartsWith("Add", StringComparison.Ordinal) || entry.StartsWith("Remove", StringComparison.Ordinal) || entry.StartsWith("Move", StringComparison.Ordinal)))
            ? null
            : $"{events.Count} events, and not a diff of at most 64 or one Reset");

    private static ProbeStep Step(string name, Func<ProbeContext, Task<EventCheck>> act) => new(name, act);

    private static Task<EventCheck> Exactly(params string[] expected) => Task.FromResult<EventCheck>(events =>
        events.SequenceEqual(expected) ? null : $"events {string.Join(", ", events)} and not {string.Join(", ", expected)}");

    // Each event starts with one of the prefixes, one event for each prefix, in any order.
    private static Task<EventCheck> Set(params string[] prefixes) => Task.FromResult<EventCheck>(events =>
        events.Count == prefixes.Length
        && prefixes.All(prefix => events.Count(entry => entry.StartsWith(prefix, StringComparison.Ordinal)) == 1)
            ? null
            : $"events {string.Join(", ", events)} and not one each of {string.Join(", ", prefixes)}");

    private static Task<EventCheck> Only(string kind, int most) => Task.FromResult<EventCheck>(events =>
        events.Count <= most && events.All(entry => entry.StartsWith(kind, StringComparison.Ordinal))
            ? null
            : $"{events.Count} events ({string.Join(", ", events.Take(5))}), and not at most {most} of {kind}");

    private static Task<EventCheck> One(ProbeContext context, string prefix, int key) =>
        Exactly(prefix + "row " + key.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static Task<EventCheck> Removal(ProbeContext context, RowViewModel row)
    {
        int index = context.Scenario.RowsList.ItemsCell.Sample().ToList().IndexOf(row);
        context.Scenario.Remove(row.Key);

        return Exactly($"Remove {index} {row}");
    }

    // Moves the row at the index to the target index, with a score between two rows.
    private static Task<EventCheck> Moving(ProbeContext context, int index, int target)
    {
        RowViewModel row = context.Row(index);
        int score = target >= context.Count - 1
            ? 10_000_000
            : (context.ScoreAt(target) + context.ScoreAt(target + 1)) / 2;

        context.Scenario.SetScore(row.Key, score);

        return Exactly($"Move {index} {target} {row}");
    }

    private static ProbeStep Burst(int changes) =>
        new(
            $"{changes} inserts in one transaction",
            context =>
            {
                Random random = new(changes);
                int count = context.Count;

                Transaction.RunVoid(() =>
                {
                    for (int change = 0; change < changes; change++)
                    {
                        context.Scenario.Insert(1 + (10 * random.Next(count)) + (change % 9));
                    }
                });

                return changes <= 64
                    ? Task.FromResult<EventCheck>(events =>
                        events.Count == changes && events.All(entry => entry.StartsWith("Add", StringComparison.Ordinal))
                            ? null
                            : $"{events.Count} events ({string.Join(", ", events.Take(3))}), and not {changes} adds")
                    : Exactly("Reset");
            })
        {
            KeepsSelection = changes <= 64,
            KeepsFocus = changes <= 10,
            KeepsText = changes <= 10,
            MostMade = changes <= 64 ? changes : 50
        };
}
