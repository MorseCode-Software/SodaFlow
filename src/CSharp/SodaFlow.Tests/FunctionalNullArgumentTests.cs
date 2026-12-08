using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using SodaFlow.Functional;
using SodaFlow.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

// Each public member of SodaFlow.Functional throws ArgumentNullException at the call for a null
// reference argument. See NullArguments for the check.
public sealed class FunctionalNullArgumentTests
{
    [Test]
    public async Task EachPublicMemberThrowsArgumentNullExceptionForANullArgument()
    {
        (int count, List<string> failures) =
            NullArguments.Check(package: typeof(Maybe).Assembly, valueFactory: Value);

        await Assert.That(count).IsGreaterThan(0);
        await Assert.That(string.Join(separator: "\n", values: failures)).IsEmpty();
    }

    // Before, Match on a Maybe with no value did not call onSome. Thus, a null onSome got no
    // exception.
    [Test]
    public async Task MatchOfAMaybeWithNoValueAndANullFunctionThrows()
    {
        Maybe<int> maybe = Maybe.None;

        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        ArgumentNullException? e = await Assert.That(() => maybe.Match(onSome: null!, onNone: static () => 0))
            .ThrowsExactly<ArgumentNullException>();

        await Assert.That(e?.ParamName).IsEqualTo("onSome");
    }

    // Before, the member was async. Thus, the exception went into the task that it returned, and
    // not to the caller.
    [Test]
    public async Task MapOfATaskWithANullFunctionThrowsAtTheCall()
    {
        Task<Maybe<int>> task = Task.FromResult(Maybe.Some(1));

        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        ArgumentNullException? e = await Assert.That(() => task.Map<int, int>(null!))
            .ThrowsExactly<ArgumentNullException>();

        await Assert.That(e?.ParamName).IsEqualTo("f");
    }

    // Before, the explicit implementation on Maybe had no check. A Maybe with a value did not call
    // onNone. A Maybe with no value gave a task that faulted with NullReferenceException. The test
    // does not await the task, thus only an exception at the call passes.
    [Test]
    public async Task MatchNoneAsyncThroughIMaybeWithANullFunctionThrowsAtTheCall()
    {
        IMaybe some = Maybe.Some(1);
        IMaybe none = Maybe<int>.None;

        ArgumentNullException? e1 =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(() => { _ = some.MatchNoneAsync(null!); }).ThrowsExactly<ArgumentNullException>();

        ArgumentNullException? e2 =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(() => { _ = none.MatchNoneAsync(null!); }).ThrowsExactly<ArgumentNullException>();

        await Assert.That(e1?.ParamName).IsEqualTo("onNone");
        await Assert.That(e2?.ParamName).IsEqualTo("onNone");
    }

    [Test]
    public async Task TryParseWithANullProviderReadsWithTheCurrentCulture()
    {
        CultureInfo culture = CultureInfo.CurrentCulture;

        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

            await Assert.That("1,000".TryParseInt32(styles: NumberStyles.AllowThousands, provider: null))
                .IsEqualTo(Maybe.Some(1000));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    // A completed task for the members that continue a task of a Maybe, and a culture for the
    // members that parse.
    private static object? Value(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>)
            // ReSharper disable once NullableWarningSuppressionIsUsed - Task has FromResult.
            ? typeof(Task).GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(type.GetGenericArguments())
                .Invoke(obj: null, parameters: [Activator.CreateInstance(type.GetGenericArguments()[0])])
            : type == typeof(IFormatProvider)
                ? CultureInfo.InvariantCulture
                : null;
}
