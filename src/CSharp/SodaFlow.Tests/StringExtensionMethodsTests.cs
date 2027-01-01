using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class StringExtensionMethodsTests
{
    [Test]
    public async Task TestTryParseInt32()
    {
        await Assert.That("42".TryParseInt32()).IsEqualTo(Maybe.Some(42));
        await Assert.That("-42".TryParseInt32()).IsEqualTo(Maybe.Some(-42));
        await Assert.That("x".TryParseInt32()).IsEqualTo(Maybe<int>.None);
        await Assert.That(string.Empty.TryParseInt32()).IsEqualTo(Maybe<int>.None);
        await Assert.That(((string?)null).TryParseInt32()).IsEqualTo(Maybe<int>.None);
        await Assert.That("2147483648".TryParseInt32()).IsEqualTo(Maybe<int>.None);
    }

    [Test]
    public async Task TestTryParseInt32WithStyles()
    {
        await Assert.That(
                "1,234".TryParseInt32(
                    styles: NumberStyles.Integer | NumberStyles.AllowThousands,
                    provider: CultureInfo.InvariantCulture))
            .IsEqualTo(Maybe.Some(1234));

        await Assert.That("1,234".TryParseInt32(styles: NumberStyles.Integer, provider: CultureInfo.InvariantCulture))
            .IsEqualTo(Maybe<int>.None);
    }

    // Each row reads only with the style or the format that it gives. A hexadecimal number needs its
    // style, and a negative sign of "~" needs its format.
    [Test]
    public async Task TestTryParseInt64WithStyles()
    {
        await Assert.That(
                "ff".TryParseInt64(styles: NumberStyles.AllowHexSpecifier, provider: CultureInfo.InvariantCulture))
            .IsEqualTo(Maybe.Some(255L));

        await Assert.That("ff".TryParseInt64(styles: NumberStyles.Integer, provider: CultureInfo.InvariantCulture))
            .IsEqualTo(Maybe<long>.None);

        await Assert.That(
                "~7".TryParseInt64(styles: NumberStyles.Integer, provider: new NumberFormatInfo { NegativeSign = "~" }))
            .IsEqualTo(Maybe.Some(-7L));

        await Assert.That("~7".TryParseInt64(styles: NumberStyles.Integer, provider: CultureInfo.InvariantCulture))
            .IsEqualTo(Maybe<long>.None);
    }

    [Test]
    public async Task TestTryParseIntegralTypes()
    {
        await Assert.That("7".TryParseByte()).IsEqualTo(Maybe.Some((byte)7));
        await Assert.That("256".TryParseByte()).IsEqualTo(Maybe<byte>.None);
        await Assert.That("-7".TryParseSByte()).IsEqualTo(Maybe.Some((sbyte)-7));
        await Assert.That("-7".TryParseInt16()).IsEqualTo(Maybe.Some((short)-7));
        await Assert.That("7".TryParseUInt16()).IsEqualTo(Maybe.Some((ushort)7));
        await Assert.That("7".TryParseUInt32()).IsEqualTo(Maybe.Some(7u));
        await Assert.That("-7".TryParseInt64()).IsEqualTo(Maybe.Some(-7L));
        await Assert.That("7".TryParseUInt64()).IsEqualTo(Maybe.Some(7ul));
        await Assert.That("-7".TryParseUInt32()).IsEqualTo(Maybe<uint>.None);
    }

    [Test]
    public async Task TestTryParseRealTypes()
    {
        await Assert.That("1.5".TryParseSingle(styles: NumberStyles.Float, provider: CultureInfo.InvariantCulture))
            .IsEqualTo(Maybe.Some(1.5f));

        await Assert.That("1.5".TryParseDouble(styles: NumberStyles.Float, provider: CultureInfo.InvariantCulture))
            .IsEqualTo(Maybe.Some(1.5d));

        await Assert.That("1.5".TryParseDecimal(styles: NumberStyles.Number, provider: CultureInfo.InvariantCulture))
            .IsEqualTo(Maybe.Some(1.5m));

        await Assert.That("x".TryParseDouble(styles: NumberStyles.Float, provider: CultureInfo.InvariantCulture))
            .IsEqualTo(Maybe<double>.None);
    }

    [Test]
    public async Task TestTryParseBoolean()
    {
        await Assert.That("true".TryParseBoolean()).IsEqualTo(Maybe.Some(true));
        await Assert.That(" TRUE ".TryParseBoolean()).IsEqualTo(Maybe.Some(true));
        await Assert.That("False".TryParseBoolean()).IsEqualTo(Maybe.Some(false));
        await Assert.That("1".TryParseBoolean()).IsEqualTo(Maybe<bool>.None);
        await Assert.That(((string?)null).TryParseBoolean()).IsEqualTo(Maybe<bool>.None);
    }

    [Test]
    public async Task TestTryParseChar()
    {
        await Assert.That("a".TryParseChar()).IsEqualTo(Maybe.Some('a'));
        await Assert.That("ab".TryParseChar()).IsEqualTo(Maybe<char>.None);
        await Assert.That(string.Empty.TryParseChar()).IsEqualTo(Maybe<char>.None);
    }

    [Test]
    public async Task TestTryParseGuid()
    {
        Guid g = Guid.NewGuid();

        await Assert.That(g.ToString("D").TryParseGuid()).IsEqualTo(Maybe.Some(g));
        await Assert.That(g.ToString("N").TryParseGuid()).IsEqualTo(Maybe.Some(g));
        await Assert.That("not-a-guid".TryParseGuid()).IsEqualTo(Maybe<Guid>.None);
    }

    [Test]
    public async Task TestTryParseGuidExact()
    {
        Guid g = Guid.NewGuid();

        await Assert.That(g.ToString("N").TryParseGuidExact("N")).IsEqualTo(Maybe.Some(g));
        await Assert.That(g.ToString("D").TryParseGuidExact("N")).IsEqualTo(Maybe<Guid>.None);
    }

    [Test]
    public async Task TestTryParseDateTime()
    {
        await Assert.That(
                "2026-03-04".TryParseDateTime(
                    provider: CultureInfo.InvariantCulture,
                    styles: DateTimeStyles.None))
            .IsEqualTo(Maybe.Some(new DateTime(year: 2026, month: 3, day: 4)));

        await Assert.That(
                "not a date".TryParseDateTime(
                    provider: CultureInfo.InvariantCulture,
                    styles: DateTimeStyles.None))
            .IsEqualTo(Maybe<DateTime>.None);
    }

    [Test]
    public async Task TestTryParseDateTimeExact()
    {
        await Assert.That(
                "04/03/2026".TryParseDateTimeExact(
                    format: "dd/MM/yyyy",
                    provider: CultureInfo.InvariantCulture,
                    styles: DateTimeStyles.None))
            .IsEqualTo(Maybe.Some(new DateTime(year: 2026, month: 3, day: 4)));

        await Assert.That(
                "2026-03-04".TryParseDateTimeExact(
                    format: "dd/MM/yyyy",
                    provider: CultureInfo.InvariantCulture,
                    styles: DateTimeStyles.None))
            .IsEqualTo(Maybe<DateTime>.None);
    }

    [Test]
    public async Task TestTryParseDateTimeOffset()
    {
        await Assert.That(
                "2026-03-04T00:00:00+00:00".TryParseDateTimeOffset(
                    provider: CultureInfo.InvariantCulture,
                    styles: DateTimeStyles.None))
            .IsEqualTo(
                Maybe.Some(
                    new DateTimeOffset(
                        year: 2026,
                        month: 3,
                        day: 4,
                        hour: 0,
                        minute: 0,
                        second: 0,
                        offset: TimeSpan.Zero)));

        await Assert.That(
                "x".TryParseDateTimeOffset(
                    provider: CultureInfo.InvariantCulture,
                    styles: DateTimeStyles.None))
            .IsEqualTo(Maybe<DateTimeOffset>.None);
    }

    [Test]
    public async Task TestTryParseTimeSpan()
    {
        await Assert.That("01:30:00".TryParseTimeSpan(CultureInfo.InvariantCulture))
            .IsEqualTo(Maybe.Some(TimeSpan.FromMinutes(90)));

        await Assert.That("x".TryParseTimeSpan(CultureInfo.InvariantCulture)).IsEqualTo(Maybe<TimeSpan>.None);
    }

    [Test]
    public async Task TestTryParseUri()
    {
        await Assert.That("https://example.com/a".TryParseUri())
            .IsEqualTo(Maybe.Some(new Uri("https://example.com/a")));

        // On Windows, a rooted path is not an absolute URI. On each other platform, .NET reads it as
        // an absolute file URI. The net472 target has no OperatingSystem.IsWindows, thus the test
        // asks RuntimeInformation.
        Maybe<Uri> rootedPath =
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? Maybe<Uri>.None
                : Maybe.Some(new Uri("file:///a/b"));

        await Assert.That("/a/b".TryParseUri()).IsEqualTo(rootedPath);

        await Assert.That("/a/b".TryParseUri(UriKind.Relative))
            .IsEqualTo(Maybe.Some(new Uri(uriString: "/a/b", uriKind: UriKind.Relative)));
    }

    [Test]
    public async Task TestTryParseEnum()
    {
        await Assert.That("Green".TryParseEnum<Color>()).IsEqualTo(Maybe.Some(Color.Green));
        await Assert.That("green".TryParseEnum<Color>()).IsEqualTo(Maybe<Color>.None);
        await Assert.That("green".TryParseEnum<Color>(true)).IsEqualTo(Maybe.Some(Color.Green));
        await Assert.That("Mauve".TryParseEnum<Color>()).IsEqualTo(Maybe<Color>.None);
        await Assert.That(((string?)null).TryParseEnum<Color>()).IsEqualTo(Maybe<Color>.None);
    }

    [Test]
    public async Task TestTryParseEnumAcceptsUndeclaredNumbers() =>
        await Assert.That("37".TryParseEnum<Color>()).IsEqualTo(Maybe.Some((Color)37));

    [Test]
    public async Task TestTryParseDefinedEnum()
    {
        await Assert.That("Green".TryParseDefinedEnum<Color>()).IsEqualTo(Maybe.Some(Color.Green));
        await Assert.That("1".TryParseDefinedEnum<Color>()).IsEqualTo(Maybe.Some(Color.Green));
        await Assert.That("37".TryParseDefinedEnum<Color>()).IsEqualTo(Maybe<Color>.None);
        await Assert.That("green".TryParseDefinedEnum<Color>()).IsEqualTo(Maybe<Color>.None);
        await Assert.That("green".TryParseDefinedEnum<Color>(true)).IsEqualTo(Maybe.Some(Color.Green));
    }

    // Enum.TryParse combines the values of a list, and 1 | 2 is 3, which is Wednesday.
    [Test]
    public async Task TestTryParseDefinedEnumGivesNoValueForAList()
    {
        await Assert.That("Monday,Tuesday".TryParseEnum<DayOfWeek>()).IsEqualTo(Maybe.Some(DayOfWeek.Wednesday));

        await Assert.That("Monday,Tuesday".TryParseDefinedEnum<DayOfWeek>()).IsEqualTo(Maybe<DayOfWeek>.None);
        await Assert.That("Monday, Friday".TryParseDefinedEnum<DayOfWeek>()).IsEqualTo(Maybe<DayOfWeek>.None);
        await Assert.That("Monday,Monday".TryParseDefinedEnum<DayOfWeek>()).IsEqualTo(Maybe<DayOfWeek>.None);
        await Assert.That("1,2".TryParseDefinedEnum<DayOfWeek>()).IsEqualTo(Maybe<DayOfWeek>.None);
        await Assert.That("monday,tuesday".TryParseDefinedEnum<DayOfWeek>(true)).IsEqualTo(Maybe<DayOfWeek>.None);
        await Assert.That(" Wednesday ".TryParseDefinedEnum<DayOfWeek>()).IsEqualTo(Maybe.Some(DayOfWeek.Wednesday));
        await Assert.That(((string?)null).TryParseDefinedEnum<DayOfWeek>()).IsEqualTo(Maybe<DayOfWeek>.None);
        await Assert.That(((string?)null).TryParseDefinedEnum<DayOfWeek>(true)).IsEqualTo(Maybe<DayOfWeek>.None);
    }

#if NET
    // The reference assemblies of net472 do not have the read of the bytes that a thread allocated.
    // Thus, this test is for the newer targets only. The other targets do not have the generic
    // Enum.IsDefined, and the check boxes the value there.
    //
    // The check with a boxed value is the control. It shows that the measurement can see an
    // allocation. The control reads the type from a local. With a typeof argument, CA2263 asks for
    // the generic overload, which does not box.
    [Test]
    public async Task TestTryParseDefinedEnumAllocatesNothing()
    {
        const int calls = 1000;
        Type colorType = typeof(Color);
        int found = 0;

        for (int i = 0; i < calls; i++)
        {
            found += ParseEach();
            found += Enum.IsDefined(enumType: colorType, value: Color.Blue) ? 1 : 0;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < calls; i++)
        {
            found += ParseEach();
        }

        long withTheParse = GC.GetAllocatedBytesForCurrentThread() - before;

        before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < calls; i++)
        {
            found += Enum.IsDefined(enumType: colorType, value: Color.Blue) ? 1 : 0;
        }

        long withABox = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(withTheParse).IsEqualTo(0);
        await Assert.That(withABox).IsGreaterThan(0);
        await Assert.That(found).IsEqualTo(calls * 8);

        return;

        // Each parse that finds a value adds one. "37" is a number that Color does not declare.
        static int ParseEach() =>
            ("Green".TryParseDefinedEnum<Color>().HasValue() ? 1 : 0)
            + ("1".TryParseDefinedEnum<Color>().HasValue() ? 1 : 0)
            + ("37".TryParseDefinedEnum<Color>().HasValue() ? 1 : 0)
            + ("blue".TryParseDefinedEnum<Color>(ignoreCase: true).HasValue() ? 1 : 0);
    }
#endif

    // ReSharper disable UnusedMember.Local
    private enum Color
    {
        Red = 0,
        Green = 1,
        Blue = 2
    }
    // ReSharper restore UnusedMember.Local
}
