using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class CommonTests
{
    [Test]
    public async Task TestBaseSend1()
    {
        StreamSink<string> streamSink = Stream.CreateSink<string>();
        List<string> @out = [];
        IListener listener = streamSink.Listen(@out.Add);
        streamSink.Send("a");
        streamSink.Send("b");
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestOperationalSplit()
    {
        StreamSink<List<string>> streamSink = Stream.CreateSink<List<string>>();
        Stream<string> stream = Operational.Split<string, List<string>>(streamSink);
        List<string> @out = [];
        IListener listener = stream.Listen(@out.Add);
        streamSink.Send(["a", "b"]);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestOperationalDefer1()
    {
        StreamSink<string> streamSink = Stream.CreateSink<string>();
        Stream<string> stream = Operational.Defer(streamSink);
        List<string> @out = [];
        IListener listener = stream.Listen(@out.Add);
        streamSink.Send("a");
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ["a"], ordering: CollectionOrdering.Matching);
        List<string> out2 = [];
        IListener secondListener = stream.Listen(out2.Add);
        streamSink.Send("b");
        secondListener.Dispose();
        await Assert.That(out2).IsEquivalentTo(expected: ["b"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestOperationalDefer2()
    {
        StreamSink<string> firstStreamSink = Stream.CreateSink<string>();
        StreamSink<string> secondStreamSink = Stream.CreateSink<string>();
        Stream<string> stream = Operational.Defer(firstStreamSink).OrElse(secondStreamSink);
        List<string> @out = [];
        IListener listener = stream.Listen(@out.Add);
        firstStreamSink.Send("a");
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ["a"], ordering: CollectionOrdering.Matching);
        List<string> out2 = [];
        IListener secondListener = stream.Listen(out2.Add);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send("b");
            secondStreamSink.Send("B");
        });

        secondListener.Dispose();
        await Assert.That(out2).IsEquivalentTo(expected: ["B", "b"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestStreamOrElse1()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        Stream<int> stream = firstStreamSink.OrElse(secondStreamSink);
        List<int> @out = [];
        IListener listener = stream.Listen(@out.Add);
        firstStreamSink.Send(0);
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: [0], ordering: CollectionOrdering.Matching);
        List<int> out2 = [];
        IListener secondListener = stream.Listen(out2.Add);
        secondStreamSink.Send(10);
        secondListener.Dispose();
        await Assert.That(out2).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
        List<int> out3 = [];
        IListener thirdListener = stream.Listen(out3.Add);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(2);
            secondStreamSink.Send(20);
        });

        thirdListener.Dispose();
        await Assert.That(out3).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        List<int> out4 = [];
        IListener fourthListener = stream.Listen(out4.Add);
        secondStreamSink.Send(30);
        fourthListener.Dispose();
        await Assert.That(out4).IsEquivalentTo(expected: [30], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestOperationalDeferSimultaneous()
    {
        StreamSink<string> firstStreamSink = Stream.CreateSink<string>();
        StreamSink<string> secondStreamSink = Stream.CreateSink<string>();
        Stream<string> stream = Operational.Defer(firstStreamSink).OrElse(Operational.Defer(secondStreamSink));
        List<string> @out = [];
        IListener listener = stream.Listen(@out.Add);
        secondStreamSink.Send("A");
        listener.Dispose();
        await Assert.That(@out).IsEquivalentTo(expected: ["A"], ordering: CollectionOrdering.Matching);
        List<string> out2 = [];
        IListener secondListener = stream.Listen(out2.Add);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send("b");
            secondStreamSink.Send("B");
        });

        secondListener.Dispose();
        await Assert.That(out2).IsEquivalentTo(expected: ["b"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestUnitEqualsOperator()
    {
        Unit u1 = Unit.Value;
        Unit u2 = Unit.Value;

        await Assert.That(u1 == u2).IsTrue();
        await Assert.That(u2 == u1).IsTrue();
    }

    [Test]
    public async Task TestUnitNotEqualsOperator()
    {
        Unit u1 = Unit.Value;
        Unit u2 = Unit.Value;

        await Assert.That(u1 != u2).IsFalse();
        await Assert.That(u2 != u1).IsFalse();
    }

    // Unit has one value. Thus, it is equal to each Unit, also one in a box, and to no other object.
    [Test]
    public async Task TestUnitEqualsObject()
    {
        object boxed = default(Unit);
        object zero = 0;

        await Assert.That(Unit.Value.Equals(boxed)).IsTrue();
        await Assert.That(Unit.Value.Equals((object)Unit.Value)).IsTrue();
        await Assert.That(Unit.Value.Equals(zero)).IsFalse();
        await Assert.That(Unit.Value.Equals(null)).IsFalse();
    }

    [Test]
    public async Task TestUnitToString() => await Assert.That(Unit.Value.ToString()).IsEqualTo("()");
}
