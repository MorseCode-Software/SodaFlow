using System;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Analyzers.Tests;

/// <summary>
///     Checks that code outside SodaFlow cannot implement the non-generic views
///     of <see cref="Maybe{T}" /> and of each either. Each interface has an
///     internal member, thus a type in another assembly does not compile.
/// </summary>
internal sealed class FunctionalInterfaceTests
{
    /// <summary>
    ///     A class in another assembly that implements one of the interfaces, with an
    ///     explicit implementation of the internal member, does not compile. The
    ///     compiler gives error CS0122, because the member is not accessible from
    ///     that assembly. The interfaces of each either get the member from
    ///     <see cref="IEither" />.
    /// </summary>
    /// <param name="interfaceName">The interface that the class implements.</param>
    /// <param name="declaringInterface">The interface that declares the internal member.</param>
    [Test]
    [Arguments("IMaybe", "IMaybe")]
    [Arguments("IEither", "IEither")]
    [Arguments("IEitherOfTwo", "IEither")]
    [Arguments("IEitherOfThree", "IEither")]
    [Arguments("IEitherOfFour", "IEither")]
    [Arguments("IEitherOfFive", "IEither")]
    [Arguments("IEitherOfSix", "IEither")]
    [Arguments("IEitherOfSeven", "IEither")]
    [Arguments("IEitherOfEight", "IEither")]
    public async Task AnOutsideImplementationDoesNotCompile(string interfaceName, string declaringInterface)
    {
        string source =
            $"public sealed class Outside : SodaFlow.Functional.{interfaceName} "
            + $"{{ void SodaFlow.Functional.{declaringInterface}.Seal() {{ }} }}";

        InvalidOperationException? exception =
            await Assert.That(() => AnalyzerHarness.Compile(
                    source: source,
                    libraries: [typeof(Maybe<>).Assembly],
                    assemblyName: "Outside"))
                .ThrowsExactly<InvalidOperationException>();

        await Assert.That(exception?.Message).Contains("CS0122");
    }
}
