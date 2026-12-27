using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class MaybeExtensionMethodsTests
{
    [Test]
    public async Task TestFlatten1()
    {
        Maybe<Maybe<int>> m = Maybe.None;

        Maybe<int> result = m.Flatten();

        await Assert.That(result).IsEqualTo(Maybe<int>.None);
    }

    [Test]
    public async Task TestFlatten2()
    {
        Maybe<Maybe<int>> m = Maybe.Some(Maybe<int>.None);

        Maybe<int> result = m.Flatten();

        await Assert.That(result).IsEqualTo(Maybe<int>.None);
    }

    [Test]
    public async Task TestFlatten3()
    {
        Maybe<Maybe<int>> m = Maybe.Some(Maybe.Some(5));

        Maybe<int> result = m.Flatten();

        await Assert.That(result).IsEqualTo(Maybe.Some(5));
    }

    [Test]
    public async Task TestWhereSomeNone()
    {
        Maybe<int>[] m = [Maybe<int>.None, Maybe<int>.None, Maybe<int>.None, Maybe<int>.None, Maybe<int>.None];

        IEnumerable<int> result = m.WhereSome();

        await Assert.That(result).IsEquivalentTo(expected: Array.Empty<int>(), ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestWhereSomeSome()
    {
        Maybe<int>[] m = [Maybe<int>.None, Maybe.Some(2), Maybe.Some(5), Maybe<int>.None, Maybe.Some(7)];

        IEnumerable<int> result = m.WhereSome();

        await Assert.That(result).IsEquivalentTo(expected: [2, 5, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestWhereSomeAll()
    {
        Maybe<int>[] m = [Maybe.Some(3), Maybe.Some(2), Maybe.Some(5), Maybe.Some(4), Maybe.Some(7)];

        IEnumerable<int> result = m.WhereSome();

        await Assert.That(result).IsEquivalentTo(expected: [3, 2, 5, 4, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestAllSomeOrNoneNone()
    {
        Maybe<int>[] m = [Maybe<int>.None, Maybe<int>.None, Maybe<int>.None, Maybe<int>.None, Maybe<int>.None];

        Maybe<IReadOnlyList<int>> result = m.AllSomeOrNone();

        await Assert.That(result).IsEqualTo(Maybe<IReadOnlyList<int>>.None);
    }

    [Test]
    public async Task TestAllSomeOrNoneSome()
    {
        Maybe<int>[] m = [Maybe<int>.None, Maybe.Some(2), Maybe.Some(5), Maybe<int>.None, Maybe.Some(7)];

        Maybe<IReadOnlyList<int>> result = m.AllSomeOrNone();

        await Assert.That(result).IsEqualTo(Maybe<IReadOnlyList<int>>.None);
    }

    [Test]
    public async Task TestAllSomeOrNoneAll()
    {
        Maybe<int>[] m = [Maybe.Some(3), Maybe.Some(2), Maybe.Some(5), Maybe.Some(4), Maybe.Some(7)];

        Maybe<IReadOnlyList<int>> result = m.AllSomeOrNone();

        int[]? r = result.Match<IEnumerable<int>?>(onSome: static v => v, onNone: static () => null)?.ToArray();
        await Assert.That(r).IsNotNull();
        await Assert.That(r).IsEquivalentTo(expected: [3, 2, 5, 4, 7], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestWhereSomeEmptyAndNullSource()
    {
        await Assert.That(Array.Empty<Maybe<int>>().WhereSome())
            .IsEquivalentTo(expected: Array.Empty<int>(), ordering: CollectionOrdering.Matching);

        await Assert.That(((IEnumerable<Maybe<int>>?)null).WhereSome())
            .IsEquivalentTo(expected: Array.Empty<int>(), ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestWhereSomeKeepsDefaultValues()
    {
        Maybe<int>[] m = [Maybe.Some(0), Maybe<int>.None, Maybe.Some(0)];

        await Assert.That(m.WhereSome()).IsEquivalentTo(expected: [0, 0], ordering: CollectionOrdering.Matching);
    }

    // WhereSome reads its source only when a caller enumerates the result.
    [Test]
    public async Task TestWhereSomeIsLazy()
    {
        int reads = 0;

        IEnumerable<int> result = Source().WhereSome();

        await Assert.That(reads).IsEqualTo(0);
        await Assert.That(result).IsEquivalentTo(expected: [1, 3], ordering: CollectionOrdering.Matching);
        await Assert.That(reads).IsEqualTo(3);

        return;

        IEnumerable<Maybe<int>> Source()
        {
            reads++;
            yield return Maybe.Some(1);

            reads++;
            yield return Maybe<int>.None;

            reads++;
            yield return Maybe.Some(3);
        }
    }

    // AllSomeOrNone reads its source in the call, up to the first entry with no value, and does not
    // read the entries after it. When each entry has a value, it reads the source one time, to the
    // end. A read of the result does not read the source again.
    [Test]
    public async Task TestAllSomeOrNoneReadsUpToTheFirstEntryWithNoValue()
    {
        int reads = 0;

        Maybe<IReadOnlyList<int>> none = Source(withANone: true).AllSomeOrNone();

        await Assert.That(reads).IsEqualTo(2);
        await Assert.That(none).IsEqualTo(Maybe<IReadOnlyList<int>>.None);

        reads = 0;

        Maybe<IReadOnlyList<int>> all = Source(withANone: false).AllSomeOrNone();

        await Assert.That(reads).IsEqualTo(3);

        IEnumerable<int> values = all.Match<IEnumerable<int>>(onSome: static v => v, onNone: static () => []);

        // The test reads the result two times on purpose: a second read must not read the source.
        // ReSharper disable PossibleMultipleEnumeration
        await Assert.That(values).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
        await Assert.That(values).IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
        // ReSharper restore PossibleMultipleEnumeration
        await Assert.That(reads).IsEqualTo(3);

        return;

        IEnumerable<Maybe<int>> Source(bool withANone)
        {
            // ReSharper disable once AccessToModifiedClosure - The test sets the count to zero between the two calls.
            reads++;
            yield return Maybe.Some(1);

            reads++;
            yield return withANone ? Maybe<int>.None : Maybe.Some(2);

            reads++;
            yield return Maybe.Some(3);
        }
    }

    // A source that has no end, with an entry that has no value. AllSomeOrNone stops at that entry.
    // Thus, the call returns. The source throws after many reads. Thus, if the call reads the
    // entries after that entry, the test fails and does not hang.
    [Test]
    public async Task TestAllSomeOrNoneStopsOnASourceWithNoEndThatHasAnEntryWithNoValue()
    {
        int reads = 0;

        Maybe<IReadOnlyList<int>> result = Source().AllSomeOrNone();

        await Assert.That(result).IsEqualTo(Maybe<IReadOnlyList<int>>.None);
        await Assert.That(reads).IsEqualTo(2);

        return;

        IEnumerable<Maybe<int>> Source()
        {
            reads++;
            yield return Maybe.Some(1);

            reads++;
            yield return Maybe<int>.None;

            while (true)
            {
                reads++;

                if (reads > 1000)
                {
                    throw new InvalidOperationException("AllSomeOrNone read after the entry with no value.");
                }

                yield return Maybe.Some(reads);
            }
        }
    }

    // A Maybe of a nullable reference type can hold null as its value. That is a value, and
    // WhereSome and AllSomeOrNone keep it.
    [Test]
    public async Task TestWhereSomeAndAllSomeOrNoneKeepAValueThatIsNull()
    {
        Maybe<string?>[] withANone = [Maybe.Some<string?>(null), Maybe<string?>.None, Maybe.Some<string?>("a")];
        Maybe<string?>[] each = [Maybe.Some<string?>(null), Maybe.Some<string?>("a")];

        await Assert.That(withANone.WhereSome())
            .IsEquivalentTo(expected: [null, "a"], ordering: CollectionOrdering.Matching);

        IEnumerable<string?> values =
            each.AllSomeOrNone().Match<IEnumerable<string?>>(onSome: static v => v, onNone: static () => ["none"]);

        await Assert.That(values).IsEquivalentTo(expected: [null, "a"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestAllSomeOrNoneWithSelectorAll()
    {
        string[] source = ["1", "2", "3"];

        Maybe<IReadOnlyList<int>> result = source.AllSomeOrNone(static s => s.TryParseInt32());

        await Assert.That(result.Match<IEnumerable<int>?>(onSome: static v => v, onNone: static () => null))
            .IsEquivalentTo(expected: [1, 2, 3], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestAllSomeOrNoneWithSelectorSome()
    {
        string[] source = ["1", "x", "3"];

        Maybe<IReadOnlyList<int>> result = source.AllSomeOrNone(static s => s.TryParseInt32());

        await Assert.That(result).IsEqualTo(Maybe<IReadOnlyList<int>>.None);
    }

    // The function runs on each element up to the first for which it gives no value, and not on
    // the elements after it.
    [Test]
    public async Task TestAllSomeOrNoneWithSelectorDoesNotRunTheFunctionAfterTheFirstNoValue()
    {
        string[] source = ["1", "x", "3", "4"];
        List<string> mapped = [];

        Maybe<IReadOnlyList<int>> result =
            source.AllSomeOrNone(s =>
            {
                mapped.Add(s);

                return s.TryParseInt32();
            });

        await Assert.That(result).IsEqualTo(Maybe<IReadOnlyList<int>>.None);
        await Assert.That(mapped).IsEquivalentTo(expected: ["1", "x"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestAllSomeOrNoneWithSelectorEmpty()
    {
        Maybe<IReadOnlyList<int>> result = Array.Empty<string>().AllSomeOrNone(static s => s.TryParseInt32());

        await Assert.That(result.Match<IEnumerable<int>?>(onSome: static v => v, onNone: static () => null))
            .IsEquivalentTo(expected: Array.Empty<int>(), ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestToEnumerable()
    {
        await Assert.That(Maybe.Some(2).ToEnumerable())
            .IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);

        await Assert.That(Maybe<int>.None.ToEnumerable())
            .IsEquivalentTo(expected: Array.Empty<int>(), ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestToEnumerableFlattensInSelectMany()
    {
        string[] source = ["1", "x", "3"];

        IEnumerable<int> result = source.SelectMany(static s => s.TryParseInt32().ToEnumerable());

        await Assert.That(result).IsEquivalentTo(expected: [1, 3], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task TestToNullable()
    {
        await Assert.That(Maybe.Some(2).ToNullable()).IsEqualTo(2);
        await Assert.That(Maybe<int>.None.ToNullable()).IsNull();
    }

    [Test]
    public async Task TestToMaybeReference()
    {
        await Assert.That("a".ToMaybe()).IsEqualTo(Maybe.Some("a"));
        await Assert.That(((string?)null).ToMaybe()).IsEqualTo(Maybe<string>.None);
    }

    [Test]
    public async Task TestToMaybeNullable()
    {
        await Assert.That(((int?)2).ToMaybe()).IsEqualTo(Maybe.Some(2));
        await Assert.That(((int?)null).ToMaybe()).IsEqualTo(Maybe<int>.None);
    }

    [Test]
    public async Task TestToMaybeAndToNullableRoundTrip()
    {
        await Assert.That(((int?)2).ToMaybe().ToNullable()).IsEqualTo(2);
        await Assert.That(((int?)null).ToMaybe().ToNullable()).IsNull();
    }

    [Test]
    public async Task TestValueOr()
    {
        await Assert.That(Maybe.Some(2).ValueOr(9)).IsEqualTo(2);
        await Assert.That(Maybe<int>.None.ValueOr(9)).IsEqualTo(9);
    }

    [Test]
    public async Task TestValueOrLazy()
    {
        int calls = 0;

        await Assert.That(
                Maybe.Some(2)
                    .ValueOr(() =>
                    {
                        calls++;
                        return 9;
                    }))
            .IsEqualTo(2);

        await Assert.That(calls).IsEqualTo(0);

        await Assert.That(
                Maybe<int>.None.ValueOr(() =>
                {
                    calls++;
                    return 9;
                }))
            .IsEqualTo(9);

        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task TestValueOrDefault()
    {
        await Assert.That(Maybe.Some(2).ValueOrDefault()).IsEqualTo(2);
        await Assert.That(Maybe<int>.None.ValueOrDefault()).IsEqualTo(0);
        await Assert.That(Maybe<string>.None.ValueOrDefault()).IsNull();
    }

    [Test]
    public async Task TestValueOrThrow()
    {
        await Assert.That(Maybe.Some(2).ValueOrThrow(static () => new InvalidOperationException("no value")))
            .IsEqualTo(2);

        InvalidOperationException? e =
            await Assert.That(static () =>
                    Maybe<int>.None.ValueOrThrow(static () => new InvalidOperationException("no value")))
                .ThrowsExactly<InvalidOperationException>();

        await Assert.That(e?.Message).IsEqualTo("no value");
    }

    [Test]
    public async Task TestOrElse()
    {
        await Assert.That(Maybe.Some(2).OrElse(Maybe.Some(9))).IsEqualTo(Maybe.Some(2));
        await Assert.That(Maybe<int>.None.OrElse(Maybe.Some(9))).IsEqualTo(Maybe.Some(9));
        await Assert.That(Maybe<int>.None.OrElse(Maybe<int>.None)).IsEqualTo(Maybe<int>.None);
    }

    [Test]
    public async Task TestOrElseLazy()
    {
        int calls = 0;

        await Assert.That(
                Maybe.Some(2)
                    .OrElse(() =>
                    {
                        calls++;
                        return Maybe.Some(9);
                    }))
            .IsEqualTo(Maybe.Some(2));

        await Assert.That(calls).IsEqualTo(0);

        await Assert.That(
                Maybe<int>.None.OrElse(() =>
                {
                    calls++;
                    return Maybe.Some(9);
                }))
            .IsEqualTo(Maybe.Some(9));

        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task TestOrElseChains()
    {
        Maybe<int> result = Maybe<int>.None.OrElse(Maybe<int>.None).OrElse(Maybe.Some(3));

        await Assert.That(result).IsEqualTo(Maybe.Some(3));
    }

    [Test]
    public async Task TestLift2()
    {
        await Assert.That(Maybe.Some(2).Lift(b: Maybe.Some(3), f: static (a, b) => a + b)).IsEqualTo(Maybe.Some(5));

        await Assert.That(Maybe<int>.None.Lift(b: Maybe.Some(3), f: static (a, b) => a + b)).IsEqualTo(Maybe<int>.None);

        await Assert.That(Maybe.Some(2).Lift(b: Maybe<int>.None, f: static (a, b) => a + b)).IsEqualTo(Maybe<int>.None);
    }

    [Test]
    public async Task TestLift2DoesNotRunFunctionWithoutBothValues()
    {
        int calls = 0;

        Maybe<int> result =
            Maybe.Some(2)
                .Lift(
                    b: Maybe<int>.None,
                    f: (a, b) =>
                    {
                        calls++;
                        return a + b;
                    });

        await Assert.That(result).IsEqualTo(Maybe<int>.None);
        await Assert.That(calls).IsEqualTo(0);
    }

    [Test]
    public async Task TestLift3()
    {
        await Assert.That(Maybe.Some(2).Lift(b: Maybe.Some(3), c: Maybe.Some(4), f: static (a, b, c) => a + b + c))
            .IsEqualTo(Maybe.Some(9));

        await Assert.That(Maybe.Some(2).Lift(b: Maybe<int>.None, c: Maybe.Some(4), f: static (a, b, c) => a + b + c))
            .IsEqualTo(Maybe<int>.None);
    }

    [Test]
    public async Task TestLift4()
    {
        await Assert.That(
                Maybe.Some(2)
                    .Lift(
                        b: Maybe.Some(3),
                        c: Maybe.Some(4),
                        d: Maybe.Some(5),
                        f: static (a, b, c, d) => a + b + c + d))
            .IsEqualTo(Maybe.Some(14));

        await Assert.That(
                Maybe.Some(2)
                    .Lift(
                        b: Maybe.Some(3),
                        c: Maybe.Some(4),
                        d: Maybe<int>.None,
                        f: static (a, b, c, d) => a + b + c + d))
            .IsEqualTo(Maybe<int>.None);
    }
}
