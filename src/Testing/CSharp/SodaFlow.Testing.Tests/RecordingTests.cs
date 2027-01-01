using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Testing.Tests;

public sealed class RecordingTests
{
    [Test]
    public async Task ARecordingOfAStreamHoldsEachValueInItsOrder()
    {
        StreamSink<int> valuesStreamSink = StreamSink.Create<int>();
        using Recording<int> values = valuesStreamSink.Record();

        valuesStreamSink.Send(1);
        valuesStreamSink.Send(2);

        await Assert.That(values).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(values.Count).IsEqualTo(2);
        await Assert.That(values[1]).IsEqualTo(2);
    }

    [Test]
    public async Task ARecordingOfACellStartsWithTheCurrentValue()
    {
        CellSink<string> nameCellSink = CellSink.Create("a");
        using Recording<string> names = nameCellSink.Record();

        await Assert.That(names).IsEquivalentTo(expected: ["a"], ordering: CollectionOrdering.Matching);

        nameCellSink.Send("b");

        await Assert.That(names).IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TakeAllGivesTheValuesAndRemovesThem()
    {
        StreamSink<int> valuesStreamSink = StreamSink.Create<int>();
        using Recording<int> values = valuesStreamSink.Record();

        valuesStreamSink.Send(1);
        valuesStreamSink.Send(2);

        await Assert.That(values.TakeAll()).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(values).IsEmpty();

        valuesStreamSink.Send(3);

        await Assert.That(values.TakeAll()).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ADisposalStopsTheRecordingAndKeepsTheValues()
    {
        StreamSink<int> valuesStreamSink = StreamSink.Create<int>();
        Recording<int> values = valuesStreamSink.Record();

        valuesStreamSink.Send(1);
        values.Dispose();
        valuesStreamSink.Send(2);
        values.Dispose();

        await Assert.That(values).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // The values of one transaction come as the stream gives them: one value for each transaction.
    [Test]
    public async Task ARecordingGetsOneValueForEachTransaction()
    {
        StreamSink<int> valuesStreamSink = StreamSink.Create<int>(static (first, second) => first + second);
        using Recording<int> values = valuesStreamSink.Record();

        Transaction.RunVoid(() =>
        {
            valuesStreamSink.Send(1);
            valuesStreamSink.Send(2);
        });

        await Assert.That(values).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }
}
