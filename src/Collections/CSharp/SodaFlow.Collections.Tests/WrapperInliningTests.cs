using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using SodaFlow.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

// The rule for MethodImplOptions.NoInlining on the public wrappers, which CONTRIBUTING.md states,
// for the C# package SodaFlow.Collections. The C# compiler never inlines. The JIT checks access in
// the context of the method that it inlines. Thus, no C# wrapper has the attribute. SodaFlow.Tests
// does the same check for SodaFlow, and each F# test project checks its own package.
public sealed class WrapperInliningTests
{
    [Test]
    public async Task NoPublicMethodStopsTheJitFromInliningIt()
    {
        Assembly package = typeof(CollectionExtensionMethods).Assembly;

        List<string> marked =
        [
            .. WrapperMethods.PublicMethods(package)
                .Where(WrapperMethods.IsNotToBeInlined)
                .Select(WrapperMethods.Name)
        ];

        await Assert.That(string.Join(separator: "\n", values: marked)).IsEmpty();
    }
}
