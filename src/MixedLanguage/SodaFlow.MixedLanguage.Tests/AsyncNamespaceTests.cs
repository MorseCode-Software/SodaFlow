using System;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Async;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.MixedLanguage.Tests;

/// <summary>
///     This project references the F# async package and the C# async packages.
///     The F# module of that package compiles to a class. If that class has the
///     name of the namespace SodaFlow.Async, C# cannot name a type of the
///     namespace. Then this file does not compile (CS0434).
/// </summary>
public sealed class AsyncNamespaceTests
{
    [Test]
    public async Task CSharpNamesEachAsyncTypeBesideTheFSharpAsyncPackage()
    {
        Type[] types =
        [
            typeof(AsyncItemStatus),
            typeof(AsyncMapStatus<int>),
            typeof(AsyncItemsSnapshot<int>),
            typeof(MapAsyncDeliveryExceptionBase),
            typeof(MapAsyncDeliveryException)
        ];

        await Assert.That(types.Select(static type => type.Namespace ?? string.Empty).Distinct()).IsEquivalentTo(["SodaFlow.Async"]);

        // The C# wrapper and the F# module each declare a MapAsyncDeliveryException. The F# type is
        // nested in the class of the module, thus the name in this namespace is the C# type.
        await Assert.That(typeof(MapAsyncDeliveryException).Assembly.GetName().Name).IsEqualTo("SodaFlow.Async");
    }

    [Test]
    public async Task TheFSharpAsyncModuleIsAClassInTheNamespaceOfItsAssembly()
    {
        await Assert.That(typeof(FSharp.Async).FullName).IsEqualTo("SodaFlow.FSharp.Async");
        await Assert.That(typeof(FSharp.Async).Assembly.GetName().Name).IsEqualTo("SodaFlow.FSharp.Async");

        await Assert.That(typeof(FSharp.Async.MapAsyncDeliveryException).FullName)
            .IsEqualTo("SodaFlow.FSharp.Async+MapAsyncDeliveryException");
    }
}
