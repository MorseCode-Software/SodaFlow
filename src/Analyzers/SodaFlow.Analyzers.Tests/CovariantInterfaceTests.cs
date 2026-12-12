using System;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Analyzers.Tests;

/// <summary>
///     Checks that code outside SodaFlow cannot implement the covariant
///     interfaces. Each interface has an internal member, thus a type in
///     another assembly does not compile.
/// </summary>
internal sealed class CovariantInterfaceTests
{
    /// <summary>
    ///     A class in another assembly that implements one of the interfaces,
    ///     with an explicit implementation of each internal member, does not
    ///     compile. The compiler gives error CS0122, because the members are
    ///     not accessible from that assembly.
    /// </summary>
    /// <param name="interfaceName">The interface that the class implements.</param>
    /// <param name="members">The explicit implementations that the class tries.</param>
    [Test]
    [Arguments(
        "ICell<string>",
        "SodaFlow.Cell<TBase> SodaFlow.ICell<string>.WidenCell<TBase>() => null!; "
        + "SodaFlow.Behavior<TBase> SodaFlow.IBehavior<string>.WidenBehavior<TBase>() => null!;")]
    [Arguments("IStream<string>", "SodaFlow.Stream<TBase> SodaFlow.IStream<string>.WidenStream<TBase>() => null!;")]
    [Arguments("IBehavior<string>", "SodaFlow.Behavior<TBase> SodaFlow.IBehavior<string>.WidenBehavior<TBase>() => null!;")]
    public async Task AnOutsideImplementationDoesNotCompile(string interfaceName, string members)
    {
        string source = $"public sealed class Outside : SodaFlow.{interfaceName} {{ {members} }}";

        InvalidOperationException? exception =
            await Assert.That(() => AnalyzerHarness.Compile(
                    source: source,
                    libraries: [typeof(Cell<>).Assembly],
                    assemblyName: "Outside"))
                .ThrowsExactly<InvalidOperationException>();

        await Assert.That(exception?.Message).Contains("CS0122");
    }
}
