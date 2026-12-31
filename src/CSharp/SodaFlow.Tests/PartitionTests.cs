using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

// The merge puts two firings of one transaction together. Thus, a test fails when two streams fire for
// one value.
public sealed class PartitionTests
{
    [Test]
    public async Task PartitionOfTwoCasesFiresTheStreamOfTheCase()
    {
        StreamSink<Either<int, string>> streamSink = Stream.CreateSink<Either<int, string>>();

        (
            Stream<int> firstStream,
            Stream<string> secondStream) = streamSink.Partition();

        List<string> values = [];

        using IListener listener =
            Named(name: "First", stream: firstStream)
                .Merge(stream2: Named(name: "Second", stream: secondStream), f: Together)
                .Listen(values.Add);

        streamSink.Send(Either.First(1));
        streamSink.Send(Either.Second("b"));

        await Assert.That(values)
            .IsEquivalentTo(
                expected: ["First 1", "Second b"],
                ordering: CollectionOrdering.Matching);
    }

    // An either can hold null in each case. The stream of the case then fires null, and does not drop it.
    [Test]
    public async Task PartitionFiresANullValueOnTheStreamOfItsCase()
    {
        StreamSink<Either<string?, int?>> streamSink = Stream.CreateSink<Either<string?, int?>>();

        (
            Stream<string?> firstStream,
            Stream<int?> secondStream) = streamSink.Partition();

        List<string> values = [];

        using IListener listener =
            Named(name: "First", stream: firstStream.Map(static value => value ?? "null"))
                .Merge(
                    stream2: Named(name: "Second", stream: secondStream.Map(static value => value ?? -1)),
                    f: Together)
                .Listen(values.Add);

        streamSink.Send(Either<string?, int?>.First("a"));
        streamSink.Send(Either<string?, int?>.First(null));
        streamSink.Send(Either<string?, int?>.Second(5));
        streamSink.Send(Either<string?, int?>.Second(null));

        await Assert.That(values)
            .IsEquivalentTo(
                expected: ["First a", "First null", "Second 5", "Second -1"],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task PartitionOfThreeCasesFiresTheStreamOfTheCase()
    {
        StreamSink<Either<int, string, bool>> streamSink = Stream.CreateSink<Either<int, string, bool>>();

        (
            Stream<int> firstStream,
            Stream<string> secondStream,
            Stream<bool> thirdStream) = streamSink.Partition();

        List<string> values = [];

        using IListener listener =
            Named(name: "First", stream: firstStream)
                .Merge(stream2: Named(name: "Second", stream: secondStream), f: Together)
                .Merge(stream2: Named(name: "Third", stream: thirdStream), f: Together)
                .Listen(values.Add);

        streamSink.Send(Either.First(1));
        streamSink.Send(Either.Second("b"));
        streamSink.Send(Either.Third(true));

        await Assert.That(values)
            .IsEquivalentTo(
                expected: ["First 1", "Second b", "Third True"],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task PartitionOfFourCasesFiresTheStreamOfTheCase()
    {
        StreamSink<Either<int, string, bool, char>> streamSink = Stream.CreateSink<Either<int, string, bool, char>>();

        (
            Stream<int> firstStream,
            Stream<string> secondStream,
            Stream<bool> thirdStream,
            Stream<char> fourthStream) = streamSink.Partition();

        List<string> values = [];

        using IListener listener =
            Named(name: "First", stream: firstStream)
                .Merge(stream2: Named(name: "Second", stream: secondStream), f: Together)
                .Merge(stream2: Named(name: "Third", stream: thirdStream), f: Together)
                .Merge(stream2: Named(name: "Fourth", stream: fourthStream), f: Together)
                .Listen(values.Add);

        streamSink.Send(Either.First(1));
        streamSink.Send(Either.Second("b"));
        streamSink.Send(Either.Third(true));
        streamSink.Send(Either.Fourth('d'));

        await Assert.That(values)
            .IsEquivalentTo(
                expected: ["First 1", "Second b", "Third True", "Fourth d"],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task PartitionOfFiveCasesFiresTheStreamOfTheCase()
    {
        StreamSink<Either<int, string, bool, char, long>> streamSink = Stream.CreateSink<Either<int, string, bool, char, long>>();

        (
            Stream<int> firstStream,
            Stream<string> secondStream,
            Stream<bool> thirdStream,
            Stream<char> fourthStream,
            Stream<long> fifthStream) = streamSink.Partition();

        List<string> values = [];

        using IListener listener =
            Named(name: "First", stream: firstStream)
                .Merge(stream2: Named(name: "Second", stream: secondStream), f: Together)
                .Merge(stream2: Named(name: "Third", stream: thirdStream), f: Together)
                .Merge(stream2: Named(name: "Fourth", stream: fourthStream), f: Together)
                .Merge(stream2: Named(name: "Fifth", stream: fifthStream), f: Together)
                .Listen(values.Add);

        streamSink.Send(Either.First(1));
        streamSink.Send(Either.Second("b"));
        streamSink.Send(Either.Third(true));
        streamSink.Send(Either.Fourth('d'));
        streamSink.Send(Either.Fifth(5L));

        await Assert.That(values)
            .IsEquivalentTo(
                expected: ["First 1", "Second b", "Third True", "Fourth d", "Fifth 5"],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task PartitionOfSixCasesFiresTheStreamOfTheCase()
    {
        StreamSink<Either<int, string, bool, char, long, double>> streamSink = Stream.CreateSink<Either<int, string, bool, char, long, double>>();

        (
            Stream<int> firstStream,
            Stream<string> secondStream,
            Stream<bool> thirdStream,
            Stream<char> fourthStream,
            Stream<long> fifthStream,
            Stream<double> sixthStream) = streamSink.Partition();

        List<string> values = [];

        using IListener listener =
            Named(name: "First", stream: firstStream)
                .Merge(stream2: Named(name: "Second", stream: secondStream), f: Together)
                .Merge(stream2: Named(name: "Third", stream: thirdStream), f: Together)
                .Merge(stream2: Named(name: "Fourth", stream: fourthStream), f: Together)
                .Merge(stream2: Named(name: "Fifth", stream: fifthStream), f: Together)
                .Merge(stream2: Named(name: "Sixth", stream: sixthStream), f: Together)
                .Listen(values.Add);

        streamSink.Send(Either.First(1));
        streamSink.Send(Either.Second("b"));
        streamSink.Send(Either.Third(true));
        streamSink.Send(Either.Fourth('d'));
        streamSink.Send(Either.Fifth(5L));
        streamSink.Send(Either.Sixth(6.5));

        await Assert.That(values)
            .IsEquivalentTo(
                expected: ["First 1", "Second b", "Third True", "Fourth d", "Fifth 5", "Sixth 6.5"],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task PartitionOfSevenCasesFiresTheStreamOfTheCase()
    {
        StreamSink<Either<int, string, bool, char, long, double, decimal>> streamSink = Stream.CreateSink<Either<int, string, bool, char, long, double, decimal>>();

        (
            Stream<int> firstStream,
            Stream<string> secondStream,
            Stream<bool> thirdStream,
            Stream<char> fourthStream,
            Stream<long> fifthStream,
            Stream<double> sixthStream,
            Stream<decimal> seventhStream) = streamSink.Partition();

        List<string> values = [];

        using IListener listener =
            Named(name: "First", stream: firstStream)
                .Merge(stream2: Named(name: "Second", stream: secondStream), f: Together)
                .Merge(stream2: Named(name: "Third", stream: thirdStream), f: Together)
                .Merge(stream2: Named(name: "Fourth", stream: fourthStream), f: Together)
                .Merge(stream2: Named(name: "Fifth", stream: fifthStream), f: Together)
                .Merge(stream2: Named(name: "Sixth", stream: sixthStream), f: Together)
                .Merge(stream2: Named(name: "Seventh", stream: seventhStream), f: Together)
                .Listen(values.Add);

        streamSink.Send(Either.First(1));
        streamSink.Send(Either.Second("b"));
        streamSink.Send(Either.Third(true));
        streamSink.Send(Either.Fourth('d'));
        streamSink.Send(Either.Fifth(5L));
        streamSink.Send(Either.Sixth(6.5));
        streamSink.Send(Either.Seventh(7m));

        await Assert.That(values)
            .IsEquivalentTo(
                expected: ["First 1", "Second b", "Third True", "Fourth d", "Fifth 5", "Sixth 6.5", "Seventh 7"],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task PartitionOfEightCasesFiresTheStreamOfTheCase()
    {
        StreamSink<Either<int, string, bool, char, long, double, decimal, byte>> streamSink = Stream.CreateSink<Either<int, string, bool, char, long, double, decimal, byte>>();

        (
            Stream<int> firstStream,
            Stream<string> secondStream,
            Stream<bool> thirdStream,
            Stream<char> fourthStream,
            Stream<long> fifthStream,
            Stream<double> sixthStream,
            Stream<decimal> seventhStream,
            Stream<byte> eighthStream) = streamSink.Partition();

        List<string> values = [];

        using IListener listener =
            Named(name: "First", stream: firstStream)
                .Merge(stream2: Named(name: "Second", stream: secondStream), f: Together)
                .Merge(stream2: Named(name: "Third", stream: thirdStream), f: Together)
                .Merge(stream2: Named(name: "Fourth", stream: fourthStream), f: Together)
                .Merge(stream2: Named(name: "Fifth", stream: fifthStream), f: Together)
                .Merge(stream2: Named(name: "Sixth", stream: sixthStream), f: Together)
                .Merge(stream2: Named(name: "Seventh", stream: seventhStream), f: Together)
                .Merge(stream2: Named(name: "Eighth", stream: eighthStream), f: Together)
                .Listen(values.Add);

        streamSink.Send(Either.First(1));
        streamSink.Send(Either.Second("b"));
        streamSink.Send(Either.Third(true));
        streamSink.Send(Either.Fourth('d'));
        streamSink.Send(Either.Fifth(5L));
        streamSink.Send(Either.Sixth(6.5));
        streamSink.Send(Either.Seventh(7m));
        streamSink.Send(Either.Eighth((byte)8));

        await Assert.That(values)
            .IsEquivalentTo(
                expected: ["First 1", "Second b", "Third True", "Fourth d", "Fifth 5", "Sixth 6.5", "Seventh 7", "Eighth 8"],
                ordering: CollectionOrdering.Matching);
    }

    private static Stream<string> Named<T>(string name, Stream<T> stream) =>
        stream.Map(value => name + " " + Convert.ToString(value: value, provider: CultureInfo.InvariantCulture));

    private static string Together(string first, string second) => first + " and " + second;
}
