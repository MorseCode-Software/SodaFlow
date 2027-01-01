using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Testing.Tests;

// Each public member of the C# package SodaFlow.Testing throws ArgumentNullException at the call
// for a null reference argument. See NullArguments for the check.
public sealed class NullArgumentTests
{
    [Test]
    public async Task EachPublicMemberThrowsArgumentNullExceptionForANullArgument()
    {
        (int count, List<string> failures) =
            NullArguments.Check(package: typeof(RecordExtensions).Assembly, valueFactory: Value);

        await Assert.That(count).IsGreaterThan(0);
        await Assert.That(string.Join(separator: "\n", values: failures)).IsEmpty();
    }

    // The values of the types of this package, which the check cannot make itself. The check tries
    // int for the type argument of the timer system, and disposes of each value after the call.
    private static object? Value(Type type) => type == typeof(ManualTimerSystem<int>) ? new ManualTimerSystem<int>(start: 0) : null;
}
