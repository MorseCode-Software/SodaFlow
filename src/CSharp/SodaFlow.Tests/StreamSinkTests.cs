using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class StreamSinkTests
{
    // A sink whose firings carry no value, such as the clicks of a button, sends with no argument.
    [Test]
    public async Task SendWithNoValueSendsUnitOnASinkOfUnit()
    {
        StreamSink<Unit> clicksStreamSink = Stream.CreateSink<Unit>();
        List<Unit> seen = [];

        using IListener listener = clicksStreamSink.Listen(seen.Add);

        clicksStreamSink.Send();
        clicksStreamSink.Send();

        await Assert.That(seen)
            .IsEquivalentTo(expected: [Unit.Value, Unit.Value], ordering: CollectionOrdering.Matching);
    }
}
