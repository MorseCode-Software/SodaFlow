using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers <c>MergeToList</c> for a stream that fires two times in one
///     transaction, and for the check of its collection. A sink cannot fire two
///     times, because it combines its sends, thus these tests send on the stream
///     directly.
/// </summary>
public sealed class MergeToListInternalTests
{
    // The merge fires one time in each transaction. The firings of one stream stay at the position
    // of that stream, in the order in which they came.
    [Test]
    public async Task AStreamThatFiresTwoTimesGivesBothValuesAtItsPosition()
    {
        Stream<string> firstStream = new();
        Stream<string> secondStream = new();
        List<string> values = [];

        using IListener listener =
            new[] { secondStream, firstStream }.MergeToList().Listen(list => values.Add(string.Join(separator: "|", values: list)));

        FireTwoTimes(firstStream: firstStream, secondStream: secondStream);

        await Assert.That(values).IsEquivalentTo(expected: ["t1|s1|s2", "s3|s4"], ordering: CollectionOrdering.Matching);
    }

    // With one stream, the merge also fires one time in each transaction.
    [Test]
    public async Task OneStreamThatFiresTwoTimesGivesOneList()
    {
        Stream<string> firstStream = new();
        Stream<string> secondStream = new();
        List<string> values = [];

        using IListener listener =
            new[] { firstStream }.MergeToList().Listen(list => values.Add(string.Join(separator: "|", values: list)));

        FireTwoTimes(firstStream: firstStream, secondStream: secondStream);

        await Assert.That(values).IsEquivalentTo(expected: ["s1|s2", "s3|s4"], ordering: CollectionOrdering.Matching);
    }

    // The check of the elements comes before the merge links a stream. Thus, a collection with a
    // null element leaves no link on the other streams.
    [Test]
    public async Task ANullStreamThrowsBeforeTheMergeLinksAStream()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(() => new[] { streamSink, null! }.MergeToList()).ThrowsExactly<ArgumentException>();
        await Assert.That(streamSink.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    // The first transaction fires the second stream of the list two times, with the first stream
    // between them. The second transaction fires the second stream two times alone.
    private static void FireTwoTimes(Stream<string> firstStream, Stream<string> secondStream)
    {
        TransactionInternal.Apply((transaction, _) =>
        {
            firstStream.Send(transaction: transaction, a: "s1");
            secondStream.Send(transaction: transaction, a: "t1");
            firstStream.Send(transaction: transaction, a: "s2");

            return UnitInternal.Value;
        });

        TransactionInternal.Apply((transaction, _) =>
        {
            firstStream.Send(transaction: transaction, a: "s3");
            firstStream.Send(transaction: transaction, a: "s4");

            return UnitInternal.Value;
        });
    }
}
