using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class DenotationalSemanticsTests
{
    [Test]
    public async Task Test_Never_TestCase()
    {
        List<int> @out = RunSimulation<int>(Stream.Never<int>().Listen);
        await Assert.That(@out).IsEquivalentTo(expected: Array.Empty<int>(), ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_MapS_TestCase()
    {
        (Stream<int> stream, Dictionary<int, Action> sf) =
            MkStream(new Dictionary<int, int> { { 0, 5 }, { 1, 10 }, { 2, 12 } });

        List<int> @out =
            RunSimulation<int>(
                listen: stream.Map(static x => x + 1).Listen,
                firings: (IReadOnlyList<Dictionary<int, Action>>)[sf]);

        await Assert.That(@out).IsEquivalentTo(expected: [6, 11, 13], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_Snapshot_TestCase()
    {
        (Stream<char> firstStream, Dictionary<int, Action> s1F) =
            MkStream(new Dictionary<int, char> { { 0, 'a' }, { 3, 'b' }, { 5, 'c' } });

        (Stream<int> secondStream, Dictionary<int, Action> s2F) =
            MkStream(new Dictionary<int, int> { { 1, 4 }, { 5, 7 } });

        Cell<int> cell = secondStream.Hold(3);

        List<int> @out =
            RunSimulation<int>(
                listen: firstStream.Snapshot(cell).Listen,
                firings: (IReadOnlyList<Dictionary<int, Action>>)[s1F, s2F]);

        await Assert.That(@out).IsEquivalentTo(expected: [3, 4, 4], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_Merge_TestCase()
    {
        (Stream<int> firstStream, Dictionary<int, Action> s1F) =
            MkStream(new Dictionary<int, int> { { 0, 0 }, { 2, 2 } });

        (Stream<int> secondStream, Dictionary<int, Action> s2F) =
            MkStream(new Dictionary<int, int> { { 1, 10 }, { 2, 20 }, { 3, 30 } });

        List<int> @out =
            RunSimulation<int>(
                listen: firstStream.Merge(stream2: secondStream, f: static (x, y) => x + y).Listen,
                firings: (IReadOnlyList<Dictionary<int, Action>>)[s1F, s2F]);

        await Assert.That(@out).IsEquivalentTo(expected: [0, 10, 22, 30], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_Filter_TestCase()
    {
        (Stream<int> stream, Dictionary<int, Action> sf) =
            MkStream(new Dictionary<int, int> { { 0, 5 }, { 1, 6 }, { 2, 7 } });

        List<int> @out =
            RunSimulation<int>(
                listen: stream.Filter(static x => x % 2 != 0).Listen,
                firings: (IReadOnlyList<Dictionary<int, Action>>)[sf]);

        await Assert.That(@out).IsEquivalentTo(expected: [5, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_SwitchS_TestCase() =>
        await RunPermutations<char>(
            createListAndListener: static createFiringsListAndListener =>
            {
                (Stream<char> firstStream, Dictionary<int, Action> s1F) =
                    MkStream(new Dictionary<int, char> { { 0, 'a' }, { 1, 'b' }, { 2, 'c' }, { 3, 'd' } });

                (Stream<char> secondStream, Dictionary<int, Action> s2F) =
                    MkStream(new Dictionary<int, char> { { 0, 'W' }, { 1, 'X' }, { 2, 'Y' }, { 3, 'Z' } });

                (Stream<Stream<char>> switcherStream, Dictionary<int, Action> switcherF) =
                    MkStream(new Dictionary<int, Stream<char>> { { 1, secondStream } });

                Cell<Stream<char>> cell = switcherStream.Hold(firstStream);

                IReadOnlyList<(string Name, Dictionary<int, Action> Firings)> firings =
                [
                    (Name: "s1", Firings: s1F), (Name: "s2", Firings: s2F), (Name: "switcher", Firings: switcherF)
                ];

                return createFiringsListAndListener(arg1: firings, arg2: cell.SwitchS().Listen);
            },
            assert: static async @out =>
                await Assert.That(@out)
                    .IsEquivalentTo(expected: ['a', 'b', 'Y', 'Z'], ordering: CollectionOrdering.Matching));

    [Test]
    public async Task Test_Updates_TestCase()
    {
        (Stream<char> stream, Dictionary<int, Action> sf) =
            MkStream(new Dictionary<int, char> { { 1, 'b' }, { 3, 'c' } });

        Cell<char> cell = stream.Hold('a');

        List<char> @out =
            RunSimulation<char>(
                listen: cell.Updates().Listen,
                firings: (IReadOnlyList<Dictionary<int, Action>>)[sf]);

        await Assert.That(@out).IsEquivalentTo(expected: ['b', 'c'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_Value_TestCase1()
    {
        (Stream<char> stream, Dictionary<int, Action> sf) =
            MkStream(new Dictionary<int, char> { { 1, 'b' }, { 3, 'c' } });

        Cell<char> cell = stream.Hold('a');

        List<char> @out =
            RunSimulation<char>(
                listen: h => Transaction.Run(() => cell.Values().Listen(h)),
                firings: (IReadOnlyList<Dictionary<int, Action>>)[sf]);

        await Assert.That(@out).IsEquivalentTo(expected: ['a', 'b', 'c'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_Value_TestCase2()
    {
        (Stream<char> stream, Dictionary<int, Action> sf) =
            MkStream(new Dictionary<int, char> { { 0, 'b' }, { 1, 'c' }, { 3, 'd' } });

        Cell<char> cell = stream.Hold('a');

        List<char> @out =
            RunSimulation<char>(
                listen: h => Transaction.Run(() => cell.Values().Listen(h)),
                firings: (IReadOnlyList<Dictionary<int, Action>>)[sf]);

        await Assert.That(@out).IsEquivalentTo(expected: ['b', 'c', 'd'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_ListenC_TestCase1()
    {
        (Stream<char> stream, Dictionary<int, Action> sf) =
            MkStream(new Dictionary<int, char> { { 1, 'b' }, { 3, 'c' } });

        Cell<char> cell = stream.Hold('a');

        List<char> @out =
            RunSimulation<char>(listen: cell.Listen, firings: (IReadOnlyList<Dictionary<int, Action>>)[sf]);

        await Assert.That(@out).IsEquivalentTo(expected: ['a', 'b', 'c'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_ListenC_TestCase2()
    {
        (Stream<char> stream, Dictionary<int, Action> sf) =
            MkStream(new Dictionary<int, char> { { 0, 'b' }, { 1, 'c' }, { 3, 'd' } });

        Cell<char> cell = stream.Hold('a');

        List<char> @out =
            RunSimulation<char>(listen: cell.Listen, firings: (IReadOnlyList<Dictionary<int, Action>>)[sf]);

        await Assert.That(@out).IsEquivalentTo(expected: ['b', 'c', 'd'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_Split_TestCase()
    {
        (Stream<IReadOnlyList<char>> stream, ILookup<int, Action> sf) =
            MkStream(
                firings: new (int Time, IReadOnlyList<char> Value)[]
                         {
                             (Time: 0, Value: ['a', 'b']), (Time: 1, Value: ['c']), (Time: 1, Value: ['d', 'e'])
                         },
                coalesce: static (x, y) => [.. x, .. y]);

        List<char> @out =
            RunSimulation<char>(
                listen: Operational.Split<char, IReadOnlyList<char>>(stream).Listen,
                firings: [sf]);

        await Assert.That(@out)
            .IsEquivalentTo(expected: ['a', 'b', 'c', 'd', 'e'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_Constant_TestCase()
    {
        Cell<char> cell = Cell.Constant('a');
        List<char> @out = RunSimulation<char>(cell.Listen);
        await Assert.That(@out).IsEquivalentTo(expected: ['a'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_ConstantLazy_TestCase()
    {
        Cell<char> cell = Cell.ConstantLazy(LazySample.Defer(static () => 'a'));
        List<char> @out = RunSimulation<char>(cell.Listen);
        await Assert.That(@out).IsEquivalentTo(expected: ['a'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_Hold_TestCase()
    {
        (Stream<char> stream, Dictionary<int, Action> sf) =
            MkStream(new Dictionary<int, char> { { 1, 'b' }, { 3, 'c' } });

        Cell<char> cell = stream.Hold('a');

        List<char> @out =
            RunSimulation<char>(listen: cell.Listen, firings: (IReadOnlyList<Dictionary<int, Action>>)[sf]);

        await Assert.That(@out).IsEquivalentTo(expected: ['a', 'b', 'c'], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_MapC_TestCase()
    {
        (Stream<int> stream, Dictionary<int, Action> sf) = MkStream(new Dictionary<int, int> { { 2, 3 }, { 3, 5 } });
        Cell<int> cell = stream.Hold(0);

        List<int> @out =
            RunSimulation<int>(
                listen: cell.Map(static x => x + 1).Listen,
                firings: (IReadOnlyList<Dictionary<int, Action>>)[sf]);

        await Assert.That(@out).IsEquivalentTo(expected: [1, 4, 6], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_Apply_TestCase()
    {
        (Stream<int> firstStream, Dictionary<int, Action> s1F) =
            MkStream(new Dictionary<int, int> { { 1, 200 }, { 2, 300 }, { 4, 400 } });

        Cell<int> argumentCell = firstStream.Hold(100);

        (Stream<Func<int, int>> secondStream, Dictionary<int, Action> s2F) =
            MkStream(new Dictionary<int, Func<int, int>> { { 1, static x => x + 5 }, { 3, static x => x + 6 } });

        Cell<Func<int, int>> functionCell = secondStream.Hold(static x => x + 0);

        List<int> @out =
            RunSimulation<int>(
                listen: argumentCell.Apply(functionCell).Listen,
                firings: (IReadOnlyList<Dictionary<int, Action>>)[s1F, s2F]);

        await Assert.That(@out)
            .IsEquivalentTo(expected: [100, 205, 305, 306, 406], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task Test_SwitchC_TestCase1() =>
        await RunPermutations<char>(
            createListAndListener: static createFiringsListAndListener =>
            {
                (Stream<char> firstStream, Dictionary<int, Action> s1F) =
                    MkStream(new Dictionary<int, char> { { 0, 'b' }, { 1, 'c' }, { 2, 'd' }, { 3, 'e' } });

                Cell<char> firstCell = firstStream.Hold('a');

                (Stream<char> secondStream, Dictionary<int, Action> s2F) =
                    MkStream(new Dictionary<int, char> { { 0, 'W' }, { 1, 'X' }, { 2, 'Y' }, { 3, 'Z' } });

                Cell<char> secondCell = secondStream.Hold('V');

                (Stream<Cell<char>> switcherStream, Dictionary<int, Action> switcherF) =
                    MkStream(new Dictionary<int, Cell<char>> { { 1, secondCell } });

                Cell<Cell<char>> cell = switcherStream.Hold(firstCell);

                IReadOnlyList<(string Name, Dictionary<int, Action> Firings)> firings =
                [
                    (Name: "s1", Firings: s1F), (Name: "s2", Firings: s2F), (Name: "switcher", Firings: switcherF)
                ];

                return createFiringsListAndListener(arg1: firings, arg2: cell.SwitchC().Listen);
            },
            assert: static async @out =>
                await Assert.That(@out)
                    .IsEquivalentTo(expected: ['b', 'X', 'Y', 'Z'], ordering: CollectionOrdering.Matching));

    [Test]
    public async Task Test_SwitchC_TestCase2() =>
        await RunPermutations<char>(
            createListAndListener: static createFiringsListAndListener =>
            {
                (Stream<char> firstStream, Dictionary<int, Action> s1F) =
                    MkStream(new Dictionary<int, char> { { 0, 'b' }, { 1, 'c' }, { 2, 'd' }, { 3, 'e' } });

                Cell<char> firstCell = firstStream.Hold('a');

                (Stream<char> secondStream, Dictionary<int, Action> s2F) =
                    MkStream(new Dictionary<int, char> { { 1, 'X' }, { 2, 'Y' }, { 3, 'Z' } });

                Cell<char> secondCell = secondStream.Hold('W');

                (Stream<Cell<char>> switcherStream, Dictionary<int, Action> switcherF) =
                    MkStream(new Dictionary<int, Cell<char>> { { 1, secondCell } });

                Cell<Cell<char>> cell = switcherStream.Hold(firstCell);

                IReadOnlyList<(string Name, Dictionary<int, Action> Firings)> firings =
                [
                    (Name: "s1", Firings: s1F), (Name: "s2", Firings: s2F), (Name: "switcher", Firings: switcherF)
                ];

                return createFiringsListAndListener(arg1: firings, arg2: cell.SwitchC().Listen);
            },
            assert: static async @out =>
                await Assert.That(@out)
                    .IsEquivalentTo(expected: ['b', 'X', 'Y', 'Z'], ordering: CollectionOrdering.Matching));

    [Test]
    public async Task Test_SwitchC_TestCase3() =>
        await RunPermutations<char>(
            createListAndListener: static createFiringsListAndListener =>
            {
                (Stream<char> firstStream, Dictionary<int, Action> s1F) =
                    MkStream(new Dictionary<int, char> { { 0, 'b' }, { 1, 'c' }, { 2, 'd' }, { 3, 'e' } });

                Cell<char> firstCell = firstStream.Hold('a');

                (Stream<char> secondStream, Dictionary<int, Action> s2F) =
                    MkStream(new Dictionary<int, char> { { 2, 'Y' }, { 3, 'Z' } });

                Cell<char> secondCell = secondStream.Hold('X');

                (Stream<Cell<char>> switcherStream, Dictionary<int, Action> switcherF) =
                    MkStream(new Dictionary<int, Cell<char>> { { 1, secondCell } });

                Cell<Cell<char>> cell = switcherStream.Hold(firstCell);

                IReadOnlyList<(string Name, Dictionary<int, Action> Firings)> firings =
                [
                    (Name: "s1", Firings: s1F), (Name: "s2", Firings: s2F), (Name: "switcher", Firings: switcherF)
                ];

                return createFiringsListAndListener(arg1: firings, arg2: cell.SwitchC().Listen);
            },
            assert: static async @out =>
                await Assert.That(@out)
                    .IsEquivalentTo(expected: ['b', 'X', 'Y', 'Z'], ordering: CollectionOrdering.Matching));

    [Test]
    public async Task Test_SwitchC_TestCase4() =>
        await RunPermutations<char>(
            createListAndListener: static createFiringsListAndListener =>
            {
                (Stream<char> firstStream, Dictionary<int, Action> s1F) =
                    MkStream(new Dictionary<int, char> { { 0, 'b' }, { 1, 'c' }, { 2, 'd' }, { 3, 'e' } });

                Cell<char> firstCell = firstStream.Hold('a');

                (Stream<char> secondStream, Dictionary<int, Action> s2F) =
                    MkStream(new Dictionary<int, char> { { 0, 'W' }, { 1, 'X' }, { 2, 'Y' }, { 3, 'Z' } });

                Cell<char> secondCell = secondStream.Hold('V');

                (Stream<char> thirdStream, Dictionary<int, Action> s3F) =
                    MkStream(new Dictionary<int, char> { { 0, '2' }, { 1, '3' }, { 2, '4' }, { 3, '5' } });

                Cell<char> thirdCell = thirdStream.Hold('1');

                (Stream<Cell<char>> switcherStream, Dictionary<int, Action> switcherF) =
                    MkStream(new Dictionary<int, Cell<char>> { { 1, secondCell }, { 3, thirdCell } });

                Cell<Cell<char>> cell = switcherStream.Hold(firstCell);

                IReadOnlyList<(string Name, Dictionary<int, Action> Firings)> firings =
                [
                    (Name: "s1", Firings: s1F),
                    (Name: "s2", Firings: s2F),
                    (Name: "s3", Firings: s3F),
                    (Name: "switcher", Firings: switcherF)
                ];

                return createFiringsListAndListener(arg1: firings, arg2: cell.SwitchC().Listen);
            },
            assert: static async @out =>
                await Assert.That(@out)
                    .IsEquivalentTo(expected: ['b', 'X', 'Y', '5'], ordering: CollectionOrdering.Matching));

    [Test]
    public async Task Test_Sample_TestCase()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        Cell<char> cell = streamSink.Hold('a');
        char sample1 = cell.Sample();
        streamSink.Send('b');
        char sample2 = cell.Sample();
        await Assert.That(sample1).IsEqualTo('a');
        await Assert.That(sample2).IsEqualTo('b');
    }

    [Test]
    public async Task Test_SampleLazy_TestCase()
    {
        StreamSink<char> streamSink = Stream.CreateSink<char>();
        Cell<char> cell = streamSink.Hold('a');
        LazySample<char> sample1 = cell.SampleLazy();
        streamSink.Send('b');
        LazySample<char> sample2 = cell.SampleLazy();

        // Only SodaFlow reads a lazy sample. A constant cell made from one gives its value.
        await Assert.That(Cell.ConstantLazy(sample1).Sample()).IsEqualTo('a');
        await Assert.That(Cell.ConstantLazy(sample2).Sample()).IsEqualTo('b');
    }

    private static (Stream<T> Stream, Dictionary<int, Action> Firings) MkStream<T>(Dictionary<int, T> firings)
    {
        StreamSink<T> streamSink = Stream.CreateSink<T>();

        Dictionary<int, Action> f =
            firings.ToDictionary(
                keySelector: static firing => firing.Key,
                elementSelector: firing => (Action)(() => streamSink.Send(firing.Value)));

        if (f.Keys.Any(static k => k < 0))
        {
            throw new InvalidOperationException("All firings must occur at T >= 0.");
        }

        Stream<T> returnStream = streamSink;
        return (Stream: returnStream, Firings: f);
    }

    private static (Stream<T> Stream, ILookup<int, Action> Firings) MkStream<T>(
        IEnumerable<(int Time, T Value)> firings,
        Func<T, T, T> coalesce)
    {
        StreamSink<T> streamSink = Stream.CreateSink(coalesce);

        ILookup<int, Action> f =
            firings.ToLookup(
                keySelector: static firing => firing.Time,
                elementSelector: firing => (Action)(() => streamSink.Send(firing.Value)));

        if (f.Any(static g => g.Key < 0))
        {
            throw new InvalidOperationException("All firings must occur at T >= 0.");
        }

        Stream<T> returnStream = streamSink;
        return (Stream: returnStream, Firings: f);
    }

    private static List<T> RunSimulation<T>(
        Func<Action<T>, IListener> listen,
        IEnumerable<Dictionary<int, Action>> firings) =>
        RunSimulation(
            listen: listen,
            firings:
            [
                .. firings.Select(static f =>
                    f.ToLookup(keySelector: static p => p.Key, elementSelector: static p => p.Value))
            ]);

    private static List<T> RunSimulation<T>(
        Func<Action<T>, IListener> listen,
        IReadOnlyList<ILookup<int, Action>>? firings = null)
    {
        int maxKey = firings?.SelectMany(static d => d.Select(static g => g.Key)).DefaultIfEmpty(-1).Max() ?? -1;
        List<T> @out = [];
        IListener? listener = null;

        try
        {
            void Run(int t)
            {
                if (firings != null)
                {
                    foreach (Action a in firings.SelectMany(f => f[t]))
                    {
                        a();
                    }
                }
            }

            if (maxKey > -1)
            {
                listener =
                    Transaction.Run(() =>
                    {
                        IListener lLocalListener = listen(@out.Add);
                        Run(0);
                        return lLocalListener;
                    });

                for (int i = 1; i <= maxKey; i++)
                {
                    int t = i;

                    Transaction.RunVoid(() =>
                    {
                        Run(t);
                    });
                }
            }
            else
            {
                listener = listen(@out.Add);
            }
        }
        finally
        {
            listener?.Dispose();
        }

        return @out;
    }

    private static async Task RunPermutations<T>(
        Func<Func<IReadOnlyList<(string Name, Dictionary<int, Action> Firings)>, Func<Action<T>, IListener>, (
                IReadOnlyList<(string Name, Dictionary<int, Action> Firings)> FiringsList,
                Func<Action<T>, IListener>
                Listen)>, (IReadOnlyList<(string Name, Dictionary<int, Action> Firings)> FiringsList,
            Func<Action<T>, IListener> Listen)> createListAndListener,
        Func<IReadOnlyList<T>, Task> assert)
    {
        IReadOnlyList<int> indexes =
        [
            .. Enumerable.Range(
                start: 0,
                count: createListAndListener(static (fl, l) => (FiringsList: fl, Listen: l)).FiringsList.Count)
        ];

        foreach ((IReadOnlyList<(string Name, Dictionary<int, Action> Firings)> firingsList,
                     Func<Action<T>, IListener> listener) in
                 GetPermutations(indexes)
                     .Select(ii =>
                     {
                         (IReadOnlyList<(string Name, Dictionary<int, Action> Firings)> firingsList,
                                 Func<Action<T>, IListener> listen) =
                             createListAndListener(static (fl, l) => (FiringsList: fl, Listen: l));

                         return (FiringsList: ii.Select(i => firingsList[i]).ToArray(), Listen: listen);
                     }))
        {
            try
            {
                List<T> @out =
                    RunSimulation(
                        listen: listener,
                        firings: (IReadOnlyList<Dictionary<int, Action>>)
                        [
                            .. firingsList.Select(static o => o.Firings)
                        ]);

                await assert(@out);
            }
            catch
            {
                Console.WriteLine(
                    "Test failed for ordering { "
                    + string.Join(
                        separator: ", ",
                        values: firingsList.Select(static o => o.Name))
                    + " }.");

                throw;
            }
        }
    }

    private static IReadOnlyList<IReadOnlyList<T>> GetPermutations<T>(IReadOnlyList<T> list) =>
        GetPermutations(list: list, length: list.Count);

    private static IReadOnlyList<IReadOnlyList<T>> GetPermutations<T>(IReadOnlyList<T> list, int length)
    {
        if (length == 1)
        {
            return [.. list.Select(static t => new[] { t })];
        }

        return
        [
            .. GetPermutations(list: list, length: length - 1)
                .SelectMany(
                    collectionSelector: t => list.Where(e => !t.Contains(e)),
                    resultSelector: static (t1, t2) => t1.Concat([t2]).ToArray())
        ];
    }
}
