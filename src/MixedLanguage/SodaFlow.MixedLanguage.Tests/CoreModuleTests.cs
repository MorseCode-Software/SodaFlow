using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SodaFlow.Collections;
using SodaFlow.Time;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.MixedLanguage.Tests;

/// <summary>
///     This project references the F# packages SodaFlow.FSharp and
///     SodaFlow.FSharp.Collections beside the C# packages. Each F# module
///     compiles to a class. If that class has the name of a static class of
///     the C# wrapper, or of a namespace, C# cannot use that name. Then this
///     file does not compile (CS0433 or CS0434).
/// </summary>
public sealed class CoreModuleTests
{
    [Test]
    public async Task CSharpUsesEachStaticClassOfTheWrapperBesideTheFSharpPackages()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Cell<int> heldCell = streamSink.Hold(0);
        Behavior<int> constantBehavior = Behavior.Constant(1);
        LazySample<int> deferred = LazySample.Defer(static () => 3);
        List<int> updates = [];
        IListener listener = Listener.Empty;

        Transaction.RunVoid(() => listener = Operational.Updates(heldCell).Listen(updates.Add));
        streamSink.Send(2);
        listener.Dispose();

        await Assert.That(updates).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(Cell.Constant(4).Sample() + constantBehavior.Sample()).IsEqualTo(5);
        await Assert.That(deferred.Map(static value => value + 1)).IsNotNull();
        await Assert.That(typeof(SecondsTimerSystem).Namespace).IsEqualTo("SodaFlow.Time");
        await Assert.That(new Item<int, int>(identity: 1, state: 2).State).IsEqualTo(2);
        await Assert.That(typeof(ReactiveCollection<int, int, int>).Namespace).IsEqualTo("SodaFlow.Collections");
    }

    /// <summary>
    ///     SodaFlow.FSharp also has modules with the names StreamSink, CellSink,
    ///     BehaviorSink, CellStreamSink, and ForwardReference. In C#, each of these
    ///     names gives the generic type of the namespace SodaFlow.
    /// </summary>
    [Test]
    public async Task CSharpNamesEachGenericTypeThatHasAnFSharpModuleOfTheSameName()
    {
        Type[] types =
        [
            typeof(StreamSink<int>),
            typeof(CellSink<int>),
            typeof(BehaviorSink<int>),
#pragma warning disable CS0618 // The name still exists until the removal of the obsolete sink.
            typeof(CellStreamSink<int>),
#pragma warning restore CS0618 // The name still exists until the removal of the obsolete sink.
            typeof(ForwardReference<int>)
        ];

        foreach (Type type in types)
        {
            await Assert.That(type.Namespace).IsEqualTo("SodaFlow");
        }
    }

    [Test]
    public async Task EachFSharpModuleIsAClassInTheNamespaceSodaFlowFSharp()
    {
        Type[] modules =
        [
            typeof(FSharp.Behavior),
            typeof(FSharp.Cell),
            typeof(FSharp.Collections),
            typeof(FSharp.LazySample),
            typeof(FSharp.Listener),
            typeof(FSharp.Operational),
            typeof(FSharp.Stream),
            typeof(FSharp.Time),
            typeof(FSharp.Transaction)
        ];

        string[] names = [.. modules.Select(static module => $"{module.FullName} in {module.Assembly.GetName().Name}")];

        await Assert.That(names)
            .IsEquivalentTo(
                expected:
                [
                    "SodaFlow.FSharp.Behavior in SodaFlow.FSharp",
                    "SodaFlow.FSharp.Cell in SodaFlow.FSharp",
                    "SodaFlow.FSharp.Collections in SodaFlow.FSharp.Collections",
                    "SodaFlow.FSharp.LazySample in SodaFlow.FSharp",
                    "SodaFlow.FSharp.Listener in SodaFlow.FSharp",
                    "SodaFlow.FSharp.Operational in SodaFlow.FSharp",
                    "SodaFlow.FSharp.Stream in SodaFlow.FSharp",
                    "SodaFlow.FSharp.Time in SodaFlow.FSharp",
                    "SodaFlow.FSharp.Transaction in SodaFlow.FSharp"
                ],
                ordering: CollectionOrdering.Matching);
    }
}
