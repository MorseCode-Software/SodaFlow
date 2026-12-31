using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

// Each row of this table is a list of maybes that are all different. The test makes the list two
// times and compares each value of the first list against each value of the second list. Thus, it
// checks each equality member at each pair, and the hash codes of two equal values that it made
// apart. Each fault names the two values and the member.
public sealed class MaybeTableTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EachEqualityMemberAnswersForEachPair(bool ofReferences)
    {
        List<string> faults =
            ofReferences
                ? Faults<string?>(static () =>
                [
                    Maybe<string?>.None, Maybe.Some<string?>(null), Maybe.Some<string?>(new string(c: 'a', count: 1)),
                    Maybe.Some<string?>(new string(c: 'b', count: 1))
                ])
                : Faults<int>(static () => [Maybe<int>.None, Maybe.Some(0), Maybe.Some(1), Maybe.Some(2)]);

        await Assert.That(string.Join(separator: Environment.NewLine, values: faults)).IsEmpty();
    }

    [Test]
    [Arguments(null)]
    [Arguments(0)]
    [Arguments(1)]
    public async Task HasValueAndMatchFollowTheValue(int? value)
    {
        Maybe<int> maybe = value is { } held ? Maybe.Some(held) : Maybe.None;

        await Assert.That(maybe.HasValue()).IsEqualTo(value.HasValue);
        await Assert.That(maybe.Match(onSome: static v => (int?)v, onNone: static () => null)).IsEqualTo(value);
        await Assert.That(maybe.ValueOr(-1)).IsEqualTo(value ?? -1);
    }

    private static List<string> Faults<T>(Func<Maybe<T>[]> makeDistinct)
    {
        List<string> faults = [];
        Maybe<T>[] distinct = makeDistinct();
        Maybe<T>[] others = makeDistinct();

        for (int i = 0; i < distinct.Length; i++)
        {
            Maybe<T> x = distinct[i];

            for (int j = 0; j < others.Length; j++)
            {
                Maybe<T> y = others[j];
                bool expected = i == j;
                string name = $"{x} against {y}";

                Check(member: "==", actual: x == y, wanted: expected);
                Check(member: "!=", actual: x != y, wanted: !expected);
                Check(member: "Equals(object)", actual: x.Equals((object)y), wanted: expected);
                Check(member: "Equals", actual: x.Equals(y), wanted: expected);
                Check(member: "CompareTo is zero", actual: x.CompareTo(y) == 0, wanted: expected);

                if (expected && x.GetHashCode() != y.GetHashCode())
                {
                    faults.Add($"{name}: GetHashCode gives {x.GetHashCode()} and {y.GetHashCode()}");
                }

                continue;

                void Check(string member, bool actual, bool wanted)
                {
                    if (actual != wanted)
                    {
                        faults.Add($"{name}: {member} gives {actual}");
                    }
                }
            }

            // A maybe is equal only to a maybe, and never to the value that it holds.
            object? bare = x.Match(onSome: static v => (object?)v, onNone: static () => null);

            if (bare is not null && x.Equals(bare))
            {
                faults.Add($"{x}: Equals(object) of the bare value gives True");
            }

            if (x.Equals(null))
            {
                faults.Add($"{x}: Equals(object) of null gives True");
            }
        }

        return faults;
    }
}
