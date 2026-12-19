using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers <c>OrElseStreams</c> and <c>MergeStreams</c> for a stream that fires two
///     times in one transaction. A sink cannot do that, because it combines its
///     sends, thus these tests send on the stream directly. Each method gives what
///     its idiom gives.
/// </summary>
public sealed class MergeStreamsTwoFiringsTests
{
    // OrElseStreams gives the first firing of the earliest stream, as the switch of an OrElse does.
    [Test]
    public async Task OrElseStreamsGivesTheFirstOfTwoFiringsOfTheEarliestStream()
    {
        Stream<string> firstStream = new();
        Stream<string> secondStream = new();

        CellSink<IReadOnlyList<Stream<string>>> itemsCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<string>>>([secondStream, firstStream]);

        List<string> merged = [];
        List<string> idiom = [];
        using IListener mergeListener = itemsCellSink.OrElseStreams(static stream => stream).Listen(merged.Add);
        using IListener idiomListener = itemsCellSink.Map(static list => list.OrElse()).SwitchS().Listen(idiom.Add);

        FireTwoTimes(firstStream: firstStream, secondStream: secondStream);

        await Assert.That(merged).IsEquivalentTo(expected: ["t1", "s3"], ordering: CollectionOrdering.Matching);
        await Assert.That(idiom).IsEquivalentTo(expected: merged, ordering: CollectionOrdering.Matching);
    }

    // MergeStreams keeps both firings of one stream, in the order in which they came, at the
    // position of that stream. The merge with a concatenation gives the same.
    [Test]
    public async Task MergeStreamsGivesBothFiringsOfAStreamInTheOrderInWhichTheyCame()
    {
        Stream<string> firstStream = new();
        Stream<string> secondStream = new();

        CellSink<IReadOnlyList<Stream<string>>> itemsCellSink =
            Cell.CreateSink<IReadOnlyList<Stream<string>>>([secondStream, firstStream]);

        List<string> merged = [];
        List<string> idiom = [];

        using IListener mergeListener =
            itemsCellSink.MergeStreams(static stream => stream).Listen(values => merged.Add(string.Join(separator: "|", values: values)));

        using IListener idiomListener = itemsCellSink
            .Map(static list => list
                .Select(static stream => stream.Map(static IReadOnlyCollection<string> (value) => [value]))
                .Merge(static IReadOnlyCollection<string> (left, right) => [.. left, .. right]))
            .SwitchS()
            .Listen(values => idiom.Add(string.Join(separator: "|", values: values)));

        FireTwoTimes(firstStream: firstStream, secondStream: secondStream);

        await Assert.That(merged).IsEquivalentTo(expected: ["t1|s1|s2", "s3|s4"], ordering: CollectionOrdering.Matching);
        await Assert.That(idiom).IsEquivalentTo(expected: merged, ordering: CollectionOrdering.Matching);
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
