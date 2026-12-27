using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using SodaFlow.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Testing.Tests;

// The rule for MethodImplOptions.NoInlining on the public wrappers, which CONTRIBUTING.md states,
// for the C# package SodaFlow.Testing. The C# compiler never inlines, and this package reaches no
// member that a caller cannot see. Thus, no method has the attribute.
public sealed class WrapperInliningTests
{
    [Test]
    public async Task NoPublicMethodStopsTheJitFromInliningIt()
    {
        Assembly package = typeof(RecordExtensions).Assembly;

        List<string> marked =
        [
            .. WrapperMethods.PublicMethods(package)
                .Where(WrapperMethods.IsNotToBeInlined)
                .Select(WrapperMethods.Name)
        ];

        await Assert.That(string.Join(separator: "\n", values: marked)).IsEmpty();
    }
}
