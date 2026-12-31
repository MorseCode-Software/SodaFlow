using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class MergeToListTests
{
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(10)]
    public async Task EachValueOfATransactionIsInTheListInTheOrderOfTheStreams(int count)
    {
        List<StreamSink<int>> streamSinks = [];

        for (int i = 0; i < count; i++)
        {
            streamSinks.Add(Stream.CreateSink<int>());
        }

        List<string> values = [];

        using IListener listener =
            streamSinks.MergeToList().Listen(list => values.Add(string.Join(separator: ",", values: list)));

        // The sends are in the opposite order of the streams.
        Transaction.RunVoid(() =>
        {
            for (int i = count - 1; i >= 0; i--)
            {
                streamSinks[i].Send(i);
            }
        });

        streamSinks[count - 1].Send(100);

        await Assert.That(values)
            .IsEquivalentTo(
                expected: [string.Join(separator: ",", values: Numbers(count)), "100"],
                ordering: CollectionOrdering.Matching);
    }

    // A list that a listener keeps does not change in a subsequent transaction.
    [Test]
    public async Task EachTransactionGivesItsOwnList()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        List<IReadOnlyList<int>> lists = [];

        using IListener listener = new[] { firstStreamSink, secondStreamSink }.MergeToList().Listen(lists.Add);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(2);
        });

        firstStreamSink.Send(3);

        await Assert.That(lists.Count).IsEqualTo(2);
        await Assert.That(lists[0]).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(lists[1]).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    // The two maps of one stream make two lists. Thus, the merge does not add a list to itself.
    [Test]
    public async Task AStreamThatIsInTheCollectionTwoTimesGivesItsValueTwoTimes()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<IReadOnlyList<int>> lists = [];

        using IListener listener = new Stream<int>[] { streamSink, streamSink }.MergeToList().Listen(lists.Add);

        streamSink.Send(1);

        await Assert.That(lists.Count).IsEqualTo(1);
        await Assert.That(lists[0]).IsEquivalentTo(expected: [1, 1], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASplitOfTheListGivesEachValueATransaction()
    {
        StreamSink<string> firstStreamSink = Stream.CreateSink<string>();
        StreamSink<string> secondStreamSink = Stream.CreateSink<string>();
        List<string> values = [];

        using IListener listener =
            Operational.Split<string, IReadOnlyList<string>>(
                    new Stream<string>[] { firstStreamSink, secondStreamSink }.MergeToList())
                .Listen(values.Add);

        Transaction.RunVoid(() =>
        {
            secondStreamSink.Send("b");
            firstStreamSink.Send("a");
        });

        await Assert.That(values).IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task NoStreamsGiveAStreamThatDoesNotFire()
    {
        List<IReadOnlyList<int>> lists = [];

        using IListener listener = Array.Empty<Stream<int>>().MergeToList().Listen(lists.Add);

        await Assert.That(lists).IsEmpty();
    }

    [Test]
    public async Task ANullStreamThrowsAtTheCall()
    {
        ArgumentException? e =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => new[] { Stream.Never<int>(), null! }.MergeToList())
                .ThrowsExactly<ArgumentException>();

        await Assert.That(e?.ParamName).IsEqualTo("streams");
    }

    [Test]
    public async Task ANullValueStaysInTheList()
    {
        StreamSink<string?> firstStreamSink = Stream.CreateSink<string?>();
        StreamSink<string?> secondStreamSink = Stream.CreateSink<string?>();
        List<IReadOnlyList<string?>> lists = [];

        using IListener listener = new[] { firstStreamSink, secondStreamSink }.MergeToList().Listen(lists.Add);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(null);
            secondStreamSink.Send("b");
        });

        await Assert.That(lists.Count).IsEqualTo(1);
        await Assert.That(lists[0]).IsEquivalentTo(expected: [null, "b"], ordering: CollectionOrdering.Matching);
    }

    // The merge copies the collection one time. Thus, a sequence that gives its streams one time
    // gives each of them to the merge.
    [Test]
    public async Task TheCollectionOfStreamsIsReadOneTime()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        CountedSequence<Stream<int>> streams = new([firstStreamSink, secondStreamSink]);
        List<string> values = [];

        using IListener listener =
            streams.MergeToList().Listen(list => values.Add(string.Join(separator: ",", values: list)));

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(2);
        });

        await Assert.That(streams.Reads).IsEqualTo(1);
        await Assert.That(values).IsEquivalentTo(expected: ["1,2"], ordering: CollectionOrdering.Matching);
    }

    // The merge keeps the values of a transaction until it sends them. A throw after a value comes
    // and before the merge sends fails the transaction. The rank of the throw sets that, thus this
    // test tries each depth of a chain. A merge that kept the value of the failed transaction gives
    // "1,5" and not "5".
    [Test]
    [Arguments(2)]
    [Arguments(3)]
    public async Task AFailedTransactionLeavesNoValueForTheNextOne(int count)
    {
        for (int depth = 0; depth < 6; depth++)
        {
            List<StreamSink<int>> streamSinks = [];

            for (int i = 0; i < count; i++)
            {
                streamSinks.Add(Stream.CreateSink<int>());
            }

            Stream<IReadOnlyList<int>> mergedStream = streamSinks.MergeToList();
            Stream<int> chainStream = streamSinks[0];

            for (int i = 0; i < depth; i++)
            {
                chainStream = chainStream.Map(static x => x);
            }

            List<string> values = [];

            using (mergedStream.Listen(list => values.Add(string.Join(separator: ",", values: list))))
            {
                // A listener runs after each ranked node, thus the throw comes from a map, which has
                // a rank.
                using (chainStream.Map<int, int>(static _ => throw new InvalidOperationException("abort"))
                           .Listen(static _ => { }))
                {
                    await Assert.That(() => streamSinks[0].Send(1)).ThrowsExactly<InvalidOperationException>();
                }

                streamSinks[1].Send(5);
                streamSinks[count - 1].Send(6);
            }

            await Assert.That(values)
                .IsEquivalentTo(expected: ["5", "6"], ordering: CollectionOrdering.Matching)
                .Because($"the throw is at depth {depth}");
        }
    }

    // Each listener gets the same list. Thus, it is read-only: not an array, and not a list or a
    // collection that a cast can change.
    [Test]
    [Arguments(1)]
    [Arguments(3)]
    public async Task TheListCannotBeCastToATypeThatChangesIt(int count)
    {
        List<StreamSink<string>> streamSinks = [];

        for (int i = 0; i < count; i++)
        {
            streamSinks.Add(Stream.CreateSink<string>());
        }

        List<IReadOnlyList<string>> lists = [];

        using IListener listener = streamSinks.MergeToList().Listen(lists.Add);

        streamSinks[0].Send("a");

        await Assert.That(lists.Count).IsEqualTo(1);
        await Assert.That(lists[0] is string[]).IsFalse();
        await Assert.That(lists[0] is ICollection<string>).IsFalse();
        await Assert.That(lists[0] is IList<string>).IsFalse();
        await Assert.That(lists[0].Count).IsEqualTo(1);
        await Assert.That(lists[0][0]).IsEqualTo("a");
    }

    private static IEnumerable<int> Numbers(int count)
    {
        for (int i = 0; i < count; i++)
        {
            yield return i;
        }
    }

    // Gives its items, and counts each read.
    private sealed class CountedSequence<T>(in IReadOnlyList<T> items) : IEnumerable<T>
    {
        private readonly IReadOnlyList<T> items = items;

        internal int Reads { get; private set; }

        public IEnumerator<T> GetEnumerator()
        {
            this.Reads++;

            return this.items.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }
}
