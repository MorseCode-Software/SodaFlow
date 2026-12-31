using System;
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

    private static IEnumerable<int> Numbers(int count)
    {
        for (int i = 0; i < count; i++)
        {
            yield return i;
        }
    }
}
