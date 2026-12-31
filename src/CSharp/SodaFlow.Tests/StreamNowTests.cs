using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class StreamNowTests
{
    [Test]
    public async Task NowFiresOneTimeInTheTransactionThatMakesIt()
    {
        StreamSink<string> commandsStreamSink = Stream.CreateSink<string>();
        List<string> values = [];

        using IListener listener =
            Transaction.Run(() => Stream.Now("load").OrElse(commandsStreamSink).Listen(values.Add));

        commandsStreamSink.Send("save");

        await Assert.That(values).IsEquivalentTo(expected: ["load", "save"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACellHoldsTheValueOfNowAfterTheTransaction()
    {
        Cell<int> cell = Transaction.Run(static () => Stream.Now(7).Hold(0));

        await Assert.That(cell.Sample()).IsEqualTo(7);
    }

    [Test]
    public async Task AListenerInASubsequentTransactionGetsNoFiring()
    {
        Stream<int> stream = Transaction.Run(static () => Stream.Now(7));
        List<int> values = [];

        using IListener listener = stream.Listen(values.Add);

        await Assert.That(values).IsEmpty();
    }

    [Test]
    public async Task NowWithNoTransactionThrows() =>
        await Assert.That(static () => Stream.Now(7)).ThrowsExactly<InvalidOperationException>();
}
