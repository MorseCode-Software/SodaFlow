using System;
using System.Collections.Generic;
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
///     the C# wrapper, or of a namespace, C# cannot use that name, and this file
///     does not compile (CS0433 or CS0434).
/// </summary>
public sealed class CoreModuleTests
{
    [Test]
    public async Task CSharpUsesEachStaticClassOfTheWrapperBesideTheFSharpPackages()
    {
        StreamSink<int> sink = Stream.CreateSink<int>();
        Cell<int> held = sink.Hold(0);
        Behavior<int> constant = Behavior.Constant(1);
        LazySample<int> deferred = LazySample.Defer(static () => 3);
        List<int> updates = [];
        IListener listener = Listener.Empty;

        Transaction.RunVoid(() => listener = Operational.Updates(held).Listen(updates.Add));
        sink.Send(2);
        listener.Dispose();

        await Assert.That(updates).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(Cell.Constant(4).Sample() + constant.Sample()).IsEqualTo(5);
        await Assert.That(deferred.Map(static value => value + 1)).IsNotNull();
        await Assert.That(typeof(SecondsTimerSystem).Namespace).IsEqualTo("SodaFlow.Time");
        await Assert.That(new Item<int, int>(identity: 1, state: 2).State).IsEqualTo(2);
        await Assert.That(typeof(ReactiveCollection<int, int, int>).Namespace).IsEqualTo("SodaFlow.Collections");
    }

    /// <summary>
    ///     The F# modules StreamSink, CellSink, BehaviorSink, CellStreamSink, and
    ///     ForwardReference keep their names. Each C# type of the same name has a
    ///     type parameter, thus its name in metadata is different.
    /// </summary>
    [Test]
    public async Task CSharpNamesEachGenericTypeThatHasAnFSharpModuleOfTheSameName()
    {
        Type[] types =
        [
            typeof(StreamSink<int>),
            typeof(CellSink<int>),
            typeof(BehaviorSink<int>),
            typeof(CellStreamSink<int>),
            typeof(ForwardReference<int>)
        ];

        foreach (Type type in types)
        {
            await Assert.That(type.Namespace).IsEqualTo("SodaFlow");
        }
    }

    [Test]
    public async Task EachFSharpModuleCompilesToAClassWithTheModuleSuffix()
    {
        Type[] modules =
        [
            typeof(BehaviorModule),
            typeof(CellModule),
            typeof(CollectionsModule),
            typeof(LazySampleModule),
            typeof(ListenerModule),
            typeof(OperationalModule),
            typeof(StreamModule),
            typeof(TimeModule),
            typeof(TransactionModule)
        ];

        List<string> names = [];

        foreach (Type module in modules)
        {
            names.Add($"{module.FullName} in {module.Assembly.GetName().Name}");
        }

        await Assert.That(names)
            .IsEquivalentTo(
                expected:
                [
                    "SodaFlow.BehaviorModule in SodaFlow.FSharp",
                    "SodaFlow.CellModule in SodaFlow.FSharp",
                    "SodaFlow.CollectionsModule in SodaFlow.FSharp.Collections",
                    "SodaFlow.LazySampleModule in SodaFlow.FSharp",
                    "SodaFlow.ListenerModule in SodaFlow.FSharp",
                    "SodaFlow.OperationalModule in SodaFlow.FSharp",
                    "SodaFlow.StreamModule in SodaFlow.FSharp",
                    "SodaFlow.TimeModule in SodaFlow.FSharp",
                    "SodaFlow.TransactionModule in SodaFlow.FSharp"
                ],
                ordering: CollectionOrdering.Matching);
    }
}
