using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Functional;
using Either2 = SodaFlow.Functional.Either<int, int>;
using Either3 = SodaFlow.Functional.Either<int, int, int>;
using Either4 = SodaFlow.Functional.Either<int, int, int, int>;
using Either5 = SodaFlow.Functional.Either<int, int, int, int, int>;
using Either6 = SodaFlow.Functional.Either<int, int, int, int, int, int>;
using Either7 = SodaFlow.Functional.Either<int, int, int, int, int, int, int>;
using Either8 = SodaFlow.Functional.Either<int, int, int, int, int, int, int, int>;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

// Either.cs writes one pattern seven times, one time for each count of cases. Thus, an edit of one
// count can break a member there, and the other counts stay correct. Each row of this table is
// one count of cases. It checks each member at each case, against each other case, against a
// different value, and against a default instance. Each fault names the count, the case, and the
// member. The type arguments are all int, thus only the case tells two values apart.
public sealed class EitherTableTests
{
    private static readonly string[] CaseNames =
        ["First", "Second", "Third", "Fourth", "Fifth", "Sixth", "Seventh", "Eighth"];

    [Test]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    [Arguments(6)]
    [Arguments(7)]
    [Arguments(8)]
    public async Task EachMemberAnswersForEachCase(int caseCount)
    {
        IEitherTable table = Table(caseCount);

        await Assert.That(table.CaseCount).IsEqualTo(caseCount);
        await Assert.That(string.Join(separator: Environment.NewLine, values: table.Faults())).IsEmpty();
    }

    private static IEitherTable Table(int caseCount) =>
        caseCount switch
        {
            2 => new EitherTable<Either2>(
                makes: [Either2.First, Either2.Second],
                isCases: [static e => e.IsFirst(), static e => e.IsSecond()],
                tryGetCases: [static e => e.TryGetFirst(), static e => e.TryGetSecond()],
                areEqual: static (x, y) => x == y,
                areNotEqual: static (x, y) => x != y),
            3 => new EitherTable<Either3>(
                makes: [Either3.First, Either3.Second, Either3.Third],
                isCases: [static e => e.IsFirst(), static e => e.IsSecond(), static e => e.IsThird()],
                tryGetCases: [static e => e.TryGetFirst(), static e => e.TryGetSecond(), static e => e.TryGetThird()],
                areEqual: static (x, y) => x == y,
                areNotEqual: static (x, y) => x != y),
            4 => new EitherTable<Either4>(
                makes: [Either4.First, Either4.Second, Either4.Third, Either4.Fourth],
                isCases:
                [
                    static e => e.IsFirst(), static e => e.IsSecond(), static e => e.IsThird(),
                    static e => e.IsFourth()
                ],
                tryGetCases:
                [
                    static e => e.TryGetFirst(), static e => e.TryGetSecond(), static e => e.TryGetThird(),
                    static e => e.TryGetFourth()
                ],
                areEqual: static (x, y) => x == y,
                areNotEqual: static (x, y) => x != y),
            5 => new EitherTable<Either5>(
                makes: [Either5.First, Either5.Second, Either5.Third, Either5.Fourth, Either5.Fifth],
                isCases:
                [
                    static e => e.IsFirst(), static e => e.IsSecond(), static e => e.IsThird(),
                    static e => e.IsFourth(), static e => e.IsFifth()
                ],
                tryGetCases:
                [
                    static e => e.TryGetFirst(), static e => e.TryGetSecond(), static e => e.TryGetThird(),
                    static e => e.TryGetFourth(), static e => e.TryGetFifth()
                ],
                areEqual: static (x, y) => x == y,
                areNotEqual: static (x, y) => x != y),
            6 => new EitherTable<Either6>(
                makes: [Either6.First, Either6.Second, Either6.Third, Either6.Fourth, Either6.Fifth, Either6.Sixth],
                isCases:
                [
                    static e => e.IsFirst(), static e => e.IsSecond(), static e => e.IsThird(),
                    static e => e.IsFourth(), static e => e.IsFifth(), static e => e.IsSixth()
                ],
                tryGetCases:
                [
                    static e => e.TryGetFirst(), static e => e.TryGetSecond(), static e => e.TryGetThird(),
                    static e => e.TryGetFourth(), static e => e.TryGetFifth(), static e => e.TryGetSixth()
                ],
                areEqual: static (x, y) => x == y,
                areNotEqual: static (x, y) => x != y),
            7 => new EitherTable<Either7>(
                makes:
                [
                    Either7.First, Either7.Second, Either7.Third, Either7.Fourth, Either7.Fifth, Either7.Sixth,
                    Either7.Seventh
                ],
                isCases:
                [
                    static e => e.IsFirst(), static e => e.IsSecond(), static e => e.IsThird(),
                    static e => e.IsFourth(), static e => e.IsFifth(), static e => e.IsSixth(),
                    static e => e.IsSeventh()
                ],
                tryGetCases:
                [
                    static e => e.TryGetFirst(), static e => e.TryGetSecond(), static e => e.TryGetThird(),
                    static e => e.TryGetFourth(), static e => e.TryGetFifth(), static e => e.TryGetSixth(),
                    static e => e.TryGetSeventh()
                ],
                areEqual: static (x, y) => x == y,
                areNotEqual: static (x, y) => x != y),
            8 => new EitherTable<Either8>(
                makes:
                [
                    Either8.First, Either8.Second, Either8.Third, Either8.Fourth, Either8.Fifth, Either8.Sixth,
                    Either8.Seventh, Either8.Eighth
                ],
                isCases:
                [
                    static e => e.IsFirst(), static e => e.IsSecond(), static e => e.IsThird(),
                    static e => e.IsFourth(), static e => e.IsFifth(), static e => e.IsSixth(),
                    static e => e.IsSeventh(), static e => e.IsEighth()
                ],
                tryGetCases:
                [
                    static e => e.TryGetFirst(), static e => e.TryGetSecond(), static e => e.TryGetThird(),
                    static e => e.TryGetFourth(), static e => e.TryGetFifth(), static e => e.TryGetSixth(),
                    static e => e.TryGetSeventh(), static e => e.TryGetEighth()
                ],
                areEqual: static (x, y) => x == y,
                areNotEqual: static (x, y) => x != y),
            _ => throw new ArgumentOutOfRangeException(
                paramName: nameof(caseCount),
                actualValue: caseCount,
                message: null)
        };

    private interface IEitherTable
    {
        int CaseCount { get; }

        List<string> Faults();
    }

    // The members of one count of cases. The operators and the members whose names hold a case are
    // not on an interface. Thus, each count gives them as functions.
    private sealed class EitherTable<TEither> : IEitherTable
        where TEither : struct, IEquatable<TEither>
    {
        private const int Value = 1;
        private const int OtherValue = 2;

        private readonly Func<int, TEither>[] makes;
        private readonly Func<TEither, bool>[] isCases;
        private readonly Func<TEither, Maybe<int>>[] tryGetCases;
        private readonly Func<TEither, TEither, bool> areEqual;
        private readonly Func<TEither, TEither, bool> areNotEqual;

        public EitherTable(
            Func<int, TEither>[] makes,
            Func<TEither, bool>[] isCases,
            Func<TEither, Maybe<int>>[] tryGetCases,
            Func<TEither, TEither, bool> areEqual,
            Func<TEither, TEither, bool> areNotEqual)
        {
            this.makes = makes;
            this.isCases = isCases;
            this.tryGetCases = tryGetCases;
            this.areEqual = areEqual;
            this.areNotEqual = areNotEqual;
        }

        public int CaseCount => this.makes.Length;

        public List<string> Faults()
        {
            List<string> faults = [];
            string count = $"Either of {this.CaseCount}";

            for (int held = 0; held < this.CaseCount; held++)
            {
                TEither either = this.makes[held](Value);
                string name = $"{count}, {CaseNames[held]}";

                for (int asked = 0; asked < this.CaseCount; asked++)
                {
                    bool isHeld = asked == held;
                    bool isCase = this.isCases[asked](either);

                    if (isCase != isHeld)
                    {
                        faults.Add($"{name}: Is{CaseNames[asked]} gives {isCase}");
                    }

                    Maybe<int> value = this.tryGetCases[asked](either);
                    Maybe<int> expectedValue = isHeld ? Maybe.Some(Value) : Maybe.None;

                    if (value != expectedValue)
                    {
                        faults.Add($"{name}: TryGet{CaseNames[asked]} gives {value}");
                    }

                    this.AddEqualityFaults(
                        faults: faults,
                        name: $"{name} against {CaseNames[asked]}",
                        x: either,
                        y: this.makes[asked](Value),
                        expected: isHeld);
                }

                this.AddEqualityFaults(
                    faults: faults,
                    name: $"{name} against {CaseNames[held]} of a different value",
                    x: either,
                    y: this.makes[held](OtherValue),
                    expected: false);

                this.AddEqualityFaults(
                    faults: faults,
                    name: $"{name} against default",
                    x: either,
                    y: default,
                    expected: false);

                // An either is equal only to an either, and never to the value that it holds.
                if (either.Equals((object)Value))
                {
                    faults.Add($"{name}: Equals(object) of the bare value gives True");
                }

                if (either.Equals(null))
                {
                    faults.Add($"{name}: Equals(object) of null gives True");
                }
            }

            this.AddEqualityFaults(
                faults: faults,
                name: $"{count}, default against default",
                x: default,
                y: default,
                expected: true);

            return faults;
        }

        // Each equality member must give the same answer, and equal values must have equal hash codes.
        private void AddEqualityFaults(List<string> faults, string name, TEither x, TEither y, bool expected)
        {
            Check(member: "==", actual: this.areEqual(arg1: x, arg2: y), wanted: expected);
            Check(member: "!=", actual: this.areNotEqual(arg1: x, arg2: y), wanted: !expected);
            Check(member: "Equals(object)", actual: x.Equals((object)y), wanted: expected);
            Check(member: "Equals", actual: x.Equals(y), wanted: expected);

            if (expected && x.GetHashCode() != y.GetHashCode())
            {
                faults.Add($"{name}: GetHashCode gives {x.GetHashCode()} and {y.GetHashCode()}");
            }

            return;

            void Check(string member, bool actual, bool wanted)
            {
                if (actual != wanted)
                {
                    faults.Add($"{name}: {member} gives {actual}");
                }
            }
        }
    }
}
