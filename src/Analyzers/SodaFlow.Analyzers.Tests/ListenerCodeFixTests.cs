using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SodaFlow.Analyzers.CodeFixes;
using SodaFlow.Async;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Analyzers.Tests;

/// <summary>
///     Applies each fix of <see cref="DroppedListenerCodeFixProvider" /> to a
///     sample through <see cref="CodeFixHarness" />, and checks the text that it
///     gives and which fixes the provider offers.
/// </summary>
internal sealed class ListenerCodeFixTests
{
    private static readonly Assembly[] ShapeLibraries =
    [
        typeof(Cell<>).Assembly,
        typeof(CellExtensionMethods).Assembly,
        typeof(Unit).Assembly,
        typeof(AsyncMapStatus).Assembly,
        typeof(AsyncStreamExtensions).Assembly,
        typeof(Bindable.ObjectModel.DisposableGroup).Assembly
    ];

    [Test]
    public async Task TheProviderFixesTheRuleOfTheListenerAnalyzer()
    {
        await Assert.That(DroppedListenerCodeFixProvider.DiagnosticId).IsEqualTo(Diagnostics.DroppedListener.Id);

        await Assert.That(new DroppedListenerCodeFixProvider().FixableDiagnosticIds)
            .IsEquivalentTo([Diagnostics.DroppedListener.Id]);
    }

    [Test]
    public async Task ATransactionThatGivesAListenerGetsAFieldWithTheNameListener() =>
        await Assert.That(
                await Fixed(
                    source:
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            Transaction.Run(() => clicks.Listen(static _ => { }));
                        }
                    }
                    """,
                    key: DroppedListenerCodeFixProvider.FieldKey))
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private IListener? listener;

                    public void Start(StreamSink<int> clicks)
                    {
                        listener = Transaction.Run(() => clicks.Listen(static _ => { }));
                    }
                }
                """);

    // The report is on the creation of the group. A fix for the call of Add around it does not hold the group.
    [Test]
    public async Task AGroupGetsNoFix() =>
        await Assert.That(
                await Offered(
                    """
                    using SodaFlow;
                    using SodaFlow.Bindable.ObjectModel;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            new DisposableGroup().Add(clicks.Listen(static _ => { }));
                            clicks.Send(1);
                        }
                    }
                    """))
            .IsEmpty();

    [Test]
    public async Task AnEditorShowsTheTitleOfEachFix() =>
        await Assert.That(
                (await Offers(
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            clicks.Listen(static _ => { });
                            clicks.Send(1);
                        }
                    }
                    """))
                .Select(static offer => offer.Title))
            .IsEquivalentTo(["Keep the listener in a field", "Hold the listener to the end of the block with 'using'"]);

    [Test]
    public async Task AnEditorNamesTheStatusInTheTitleOfEachFix() =>
        await Assert.That(
                (await Offers(
                    """
                    using System.Threading.Tasks;
                    using SodaFlow;
                    using SodaFlow.Async;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            clicks.ListenAsync(
                                handleException: static _ => { },
                                handler: static (_, _) => Task.CompletedTask,
                                strategy: AsyncConcurrencyStrategy.Parallel());
                            clicks.Send(1);
                        }
                    }
                    """))
                .Select(static offer => offer.Title))
            .IsEquivalentTo(["Keep the status in a field", "Hold the status to the end of the block with 'using'"]);

    [Test]
    public async Task AStatusGetsAFieldOfItsTypeWithTheNameStatus()
    {
        string fixedText =
            await Fixed(
                source:
                """
                using System;
                using System.Threading.Tasks;
                using SodaFlow;
                using SodaFlow.Async;

                public sealed class Sample
                {
                    public void Start(StreamSink<string> searches, StreamSink<int> results, StreamSink<Exception> errors)
                    {
                        searches.MapAsync(
                            results: results,
                            errors: errors,
                            handleException: static _ => { },
                            operation: static (text, factory, _) => Task.FromResult(factory.FromValue(text.Length)),
                            strategy: AsyncConcurrencyStrategy.SwitchLatest());
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.FieldKey);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                using System;
                using System.Threading.Tasks;
                using SodaFlow;
                using SodaFlow.Async;

                public sealed class Sample
                {
                    private AsyncMapStatus<string, int>? searchesStatus;

                    public void Start(StreamSink<string> searches, StreamSink<int> results, StreamSink<Exception> errors)
                    {
                        searchesStatus = searches.MapAsync(
                            results: results,
                            errors: errors,
                            handleException: static _ => { },
                            operation: static (text, factory, _) => Task.FromResult(factory.FromValue(text.Length)),
                            strategy: AsyncConcurrencyStrategy.SwitchLatest());
                    }
                }
                """);
    }

    [Test]
    public async Task AStatusGetsAUsingDeclarationWithTheNameStatus()
    {
        string fixedText =
            await Fixed(
                source:
                """
                using System.Threading.Tasks;
                using SodaFlow;
                using SodaFlow.Async;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        clicks.ListenAsync(
                            handleException: static _ => { },
                            handler: static (_, _) => Task.CompletedTask,
                            strategy: AsyncConcurrencyStrategy.Parallel());
                        clicks.Send(1);
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.UsingKey);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                using System.Threading.Tasks;
                using SodaFlow;
                using SodaFlow.Async;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        using var clicksStatus = clicks.ListenAsync(
                            handleException: static _ => { },
                            handler: static (_, _) => Task.CompletedTask,
                            strategy: AsyncConcurrencyStrategy.Parallel());
                        clicks.Send(1);
                    }
                }
                """);
    }

    [Test]
    public async Task AStatementGetsAField()
    {
        string fixedText =
            await Fixed(
                source:
                """
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        clicks.Listen(static _ => { });
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.FieldKey);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private IListener? clicksListener;

                    public void Start(StreamSink<int> clicks)
                    {
                        clicksListener = clicks.Listen(static _ => { });
                    }
                }
                """);
    }

    [Test]
    public async Task AStatementGetsAUsingDeclaration()
    {
        string fixedText =
            await Fixed(
                source:
                """
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        // Listens.
                        clicks.Listen(static _ => { });
                        clicks.Send(1);
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.UsingKey);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        // Listens.
                        using var clicksListener = clicks.Listen(static _ => { });
                        clicks.Send(1);
                    }
                }
                """);
    }

    [Test]
    public async Task ADiscardGetsAFieldOrAUsingDeclaration()
    {
        const string source =
            """
            using SodaFlow;

            public sealed class Sample
            {
                public void Start(StreamSink<int> clicks)
                {
                    _ = clicks.ListenOnce(static _ => { });
                    clicks.Send(1);
                }
            }
            """;

        await Assert.That(await Fixed(source: source, key: DroppedListenerCodeFixProvider.FieldKey))
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private IListener? clicksListener;

                    public void Start(StreamSink<int> clicks)
                    {
                        clicksListener = clicks.ListenOnce(static _ => { });
                        clicks.Send(1);
                    }
                }
                """);

        await Assert.That(await Fixed(source: source, key: DroppedListenerCodeFixProvider.UsingKey))
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        using var clicksListener = clicks.ListenOnce(static _ => { });
                        clicks.Send(1);
                    }
                }
                """);
    }

    [Test]
    public async Task ADeclarationKeepsItsNameInTheFieldOrGetsTheUsingKeyword()
    {
        const string source =
            """
            using SodaFlow;

            public sealed class Sample
            {
                public void Start(StreamSink<int> clicks)
                {
                    var subscription = clicks.Listen(static _ => { });
                    clicks.Send(1);
                }
            }
            """;

        await Assert.That(await Fixed(source: source, key: DroppedListenerCodeFixProvider.FieldKey))
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private IListener? subscription;

                    public void Start(StreamSink<int> clicks)
                    {
                        subscription = clicks.Listen(static _ => { });
                        clicks.Send(1);
                    }
                }
                """);

        await Assert.That(await Fixed(source: source, key: DroppedListenerCodeFixProvider.UsingKey))
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        using var subscription = clicks.Listen(static _ => { });
                        clicks.Send(1);
                    }
                }
                """);
    }

    // The name of the local is a keyword, thus the field needs the @ also.
    [Test]
    public async Task ALocalWithTheNameOfAKeywordKeepsItsAtSign()
    {
        await Assert.That(
                await Fixed(
                    source:
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            var @event = clicks.Listen(static _ => { });
                        }
                    }
                    """,
                    key: DroppedListenerCodeFixProvider.FieldKey))
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private IListener? @event;

                    public void Start(StreamSink<int> clicks)
                    {
                        @event = clicks.Listen(static _ => { });
                    }
                }
                """);

        await Assert.That(
                await Fixed(
                    source:
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            IListener @new;
                            @new = clicks.Listen(static _ => { });
                        }
                    }
                    """,
                    key: DroppedListenerCodeFixProvider.FieldKey))
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private IListener? @new;

                    public void Start(StreamSink<int> clicks)
                    {
                        @new = clicks.Listen(static _ => { });
                    }
                }
                """);
    }

    [Test]
    public async Task ATypedDeclarationGivesTheFieldItsType()
    {
        string fixedText =
            await Fixed(
                source:
                """
                using System;
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        IDisposable held = clicks.Listen(static _ => { });
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.FieldKey);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                using System;
                using SodaFlow;

                public sealed class Sample
                {
                    private IDisposable? held;

                    public void Start(StreamSink<int> clicks)
                    {
                        held = clicks.Listen(static _ => { });
                    }
                }
                """);
    }

    [Test]
    public async Task AnAssignmentToALocalGetsAFieldAndLosesTheUnusedLocal()
    {
        const string source =
            """
            using SodaFlow;

            public sealed class Sample
            {
                public void Start(StreamSink<int> clicks)
                {
                    IListener listener;
                    listener = clicks.Listen(static _ => { });
                }
            }
            """;

        await Assert.That(await Offered(source)).IsEquivalentTo([DroppedListenerCodeFixProvider.FieldKey]);

        await Assert.That(await Fixed(source: source, key: DroppedListenerCodeFixProvider.FieldKey))
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private IListener? listener;

                    public void Start(StreamSink<int> clicks)
                    {
                        listener = clicks.Listen(static _ => { });
                    }
                }
                """);
    }

    [Test]
    public async Task AnAssignmentToOneOfTwoLocalsRemovesThatLocalOnly()
    {
        string fixedText =
            await Fixed(
                source:
                """
                using System;
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        IListener first, second;
                        first = clicks.Listen(static _ => { });
                        second = clicks.Listen(static _ => { });
                        GC.KeepAlive(second);
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.FieldKey);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                using System;
                using SodaFlow;

                public sealed class Sample
                {
                    private IListener? first;

                    public void Start(StreamSink<int> clicks)
                    {
                        IListener second;
                        first = clicks.Listen(static _ => { });
                        second = clicks.Listen(static _ => { });
                        GC.KeepAlive(second);
                    }
                }
                """);
    }

    // A lambda can run more than once, and each run writes the same field. A field fix there keeps
    // only the last listener.
    [Test]
    public async Task AnExpressionLambdaGetsNoFix() =>
        await Assert.That(
                await Offered(
                    """
                    using System;
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public Action Start(StreamSink<int> clicks) => () => clicks.Listen(static _ => { });
                    }
                    """))
            .IsEmpty();

    [Test]
    public async Task AConditionalAccessGetsAField()
    {
        string fixedText =
            await Fixed(
                source:
                """
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int>? clicks)
                    {
                        clicks?.Listen(static _ => { });
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.FieldKey);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private IListener? clicksListener;

                    public void Start(StreamSink<int>? clicks)
                    {
                        clicksListener = clicks?.Listen(static _ => { });
                    }
                }
                """);
    }

    [Test]
    public async Task TheFieldGoesAfterTheLastFieldWithAFreeName()
    {
        string fixedText =
            await Fixed(
                source:
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private readonly StreamSink<int> clicks;

                    public Sample(StreamSink<int> clicks) => this.clicks = clicks;

                    public int clicksListener => 0;

                    public void Start()
                    {
                        this.clicks.Map(static x => x).Listen(static _ => { });
                        StreamExtensionMethods.Listen(this.clicks, static _ => { });
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.FieldKey,
                at: 1);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private readonly StreamSink<int> clicks;
                    private IListener? clicksListener2;

                    public Sample(StreamSink<int> clicks) => this.clicks = clicks;

                    public int clicksListener => 0;

                    public void Start()
                    {
                        this.clicks.Map(static x => x).Listen(static _ => { });
                        clicksListener2 = StreamExtensionMethods.Listen(this.clicks, static _ => { });
                    }
                }
                """);
    }

    [Test]
    public async Task AChainGetsTheNameListener()
    {
        string fixedText =
            await Fixed(
                source:
                """
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        clicks.Map(static x => x).Listen(static _ => { });
                        clicks.Send(1);
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.UsingKey);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        using var listener = clicks.Map(static x => x).Listen(static _ => { });
                        clicks.Send(1);
                    }
                }
                """);
    }

    [Test]
    public async Task AFieldWithNoNullableAnnotationsHasNoQuestionMark()
    {
        string fixedText =
            await Fixed(
                source:
                """
                #nullable disable
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        clicks.Listen(_ => { });
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.FieldKey);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                #nullable disable
                using SodaFlow;

                public sealed class Sample
                {
                    private IListener clicksListener;

                    public void Start(StreamSink<int> clicks)
                    {
                        clicksListener = clicks.Listen(_ => { });
                    }
                }
                """);
    }

    [Test]
    public async Task AStaticMemberGetsNoField() =>
        await Assert.That(
                await Offered(
                    """
                    using SodaFlow;

                    public static class Sample
                    {
                        public static void Start(StreamSink<int> clicks)
                        {
                            clicks.Listen(static _ => { });
                            clicks.Send(1);
                        }
                    }
                    """))
            .IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);

    [Test]
    public async Task AStaticLambdaGetsNoField() =>
        await Assert.That(
                await Offered(
                    """
                    using System;
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public Action<StreamSink<int>> Start() =>
                            static clicks =>
                            {
                                clicks.Listen(static _ => { });
                                clicks.Send(1);
                            };
                    }
                    """))
            .IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);

    // Each turn of a loop writes the same field, which keeps only the last listener. The using fix
    // holds each listener to the end of its turn, as a using declaration does.
    [Test]
    public async Task ACallInTheBodyOfALoopGetsNoField()
    {
        const string source =
            """
            using System.Collections.Generic;
            using SodaFlow;

            public sealed class Sample
            {
                public void Start(IReadOnlyList<StreamSink<int>> streams)
                {
                    foreach (StreamSink<int> s in streams)
                    {
                        s.Listen(static _ => { });
                        s.Send(1);
                    }

                    for (int i = 0; i < streams.Count; i++)
                    {
                        streams[i].Listen(static _ => { });
                        streams[0].Send(1);
                    }

                    int j = 0;

                    while (j < streams.Count)
                    {
                        streams[j++].Listen(static _ => { });
                        streams[0].Send(1);
                    }

                    do
                    {
                        streams[0].Listen(static _ => { });
                        streams[0].Send(1);
                    }
                    while (j-- > 0);

                    foreach (StreamSink<int> s in streams)
                        s.Listen(static _ => { });

                    streams[0].Listen(static _ => { });
                    streams[0].Send(1);
                }
            }
            """;

        await Assert.That(await Offered(source: source, at: 0)).IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);
        await Assert.That(await Offered(source: source, at: 1)).IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);
        await Assert.That(await Offered(source: source, at: 2)).IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);
        await Assert.That(await Offered(source: source, at: 3)).IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);
        await Assert.That(await Offered(source: source, at: 4)).IsEmpty();

        // A call after the loops runs once, and gets each fix.
        await Assert.That(await Offered(source: source, at: 5))
            .IsEquivalentTo([DroppedListenerCodeFixProvider.FieldKey, DroppedListenerCodeFixProvider.UsingKey]);
    }

    // A goto after the call to a label before it is a loop, thus the call gets no field. C# does not allow a jump over a
    // using declaration in the block of the label, forward or back.
    [Test]
    [Arguments("again: clicks.Send(1); clicks.Listen(static _ => { }); if (count-- > 0) goto again;", "")]
    [Arguments("again: { clicks.Listen(static _ => { }); clicks.Send(1); } if (count-- > 0) goto again;", "SF2001.Using")]
    [Arguments("again: { clicks.Listen(static _ => { }); if (count-- > 0) goto again; }", "SF2001.Using")]
    [Arguments("if (count > 0) goto done; clicks.Listen(static _ => { }); done: clicks.Send(1);", "SF2001.Field")]
    [Arguments("if (count > 0) goto done; clicks.Listen(static _ => { }); first: done: clicks.Send(1);", "SF2001.Field")]
    [Arguments("clicks.Listen(static _ => { }); if (count > 0) goto done; clicks.Send(1); done: clicks.Send(2);", "SF2001.Field SF2001.Using")]
    [Arguments("again: if (count-- > 0) goto again; clicks.Listen(static _ => { }); clicks.Send(1);", "SF2001.Field SF2001.Using")]
    [Arguments("switch (count) { case 1: { clicks.Listen(static _ => { }); clicks.Send(1); goto case 2; } case 2: break; }", "SF2001.Field SF2001.Using")]
    [Arguments("switch (count) { case 1: break; case 2: { clicks.Listen(static _ => { }); clicks.Send(1); goto case 1; } }", "SF2001.Using")]
    [Arguments("switch (count) { default: { clicks.Listen(static _ => { }); clicks.Send(1); goto default; } }", "SF2001.Using")]
    public async Task ACallNearAGotoGetsOnlyTheFixesThatKeepItsMeaning(string body, string keys) =>
        await Assert.That(await OfferedIn(body)).IsEqualTo(keys);

    [Test]
    [Arguments("clicks.Listen(static _ => { });")]
    [Arguments("_ = clicks.Listen(static _ => { });")]
    [Arguments("var clicksListener = clicks.Listen(static _ => { });")]
    public async Task ATopLevelStatementGetsAUsingDeclaration(string statement)
    {
        string source =
            $"""
             using SodaFlow;

             StreamSink<int> clicks = Stream.CreateSink<int>();
             {statement}
             clicks.Send(1);
             """;

        await Assert.That(await Offered(source)).IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);

        await Assert.That(await Fixed(source: source, key: DroppedListenerCodeFixProvider.UsingKey))
            .IsEqualTo(
                """
                using SodaFlow;

                StreamSink<int> clicks = Stream.CreateSink<int>();
                using var clicksListener = clicks.Listen(static _ => { });
                clicks.Send(1);
                """);
    }

    // A name that a later statement declares is not free. The code sets the second local again, a goto jumps over the
    // third call, and no code runs after the fourth call.
    [Test]
    [Arguments("clicks.Listen(static _ => { }); int clicksListener = 1; clicks.Send(clicksListener);", "using var clicksListener2 =")]
    [Arguments("if (args.Length > 0) { clicks.Listen(static _ => { }); clicks.Send(1); }", "using var clicksListener =")]
    [Arguments("var listener = clicks.Listen(static _ => { }); listener = clicks.Listen(static _ => { }); listener.Dispose();", null)]
    [Arguments("if (args.Length > 0) goto done; clicks.Listen(static _ => { }); done: clicks.Send(1);", null)]
    [Arguments("clicks.Send(1); clicks.Listen(static _ => { }); void Later() => clicks.Send(1);", null)]
    public async Task ATopLevelStatementGetsAUsingDeclarationOnlyWhereItHolds(string statements, string? expected)
    {
        string source =
            $"""
             using SodaFlow;

             StreamSink<int> clicks = Stream.CreateSink<int>();
             {statements}
             """;

        if (expected == null)
        {
            await Assert.That(await Offered(source)).IsEmpty();
        }
        else
        {
            await Assert.That(await Fixed(source: source, key: DroppedListenerCodeFixProvider.UsingKey)).Contains(expected);
        }
    }

    // A using declaration disposes the listener at the end of its block. With no code after it, that is at once.
    [Test]
    [Arguments("clicks.Listen(static _ => { });", "SF2001.Field")]
    [Arguments("var listener = clicks.Listen(static _ => { });", "SF2001.Field")]
    [Arguments("clicks.Listen(static _ => { }); return;", "SF2001.Field")]
    [Arguments("clicks.Listen(static _ => { }); ; void Later() => clicks.Send(1); Later();", "SF2001.Field SF2001.Using")]
    [Arguments("clicks.Listen(static _ => { }); ; void Later() => clicks.Send(1);", "SF2001.Field")]
    [Arguments("{ clicks.Listen(static _ => { }); } clicks.Send(1);", "SF2001.Field")]
    [Arguments("while (count-- > 0) { clicks.Listen(static _ => { }); continue; }", "")]
    [Arguments("while (count-- > 0) { clicks.Listen(static _ => { }); break; }", "")]
    [Arguments("clicks.Listen(static _ => { }); while (count-- > 0) clicks.Send(1);", "SF2001.Field SF2001.Using")]
    public async Task ACallWithNoCodeAfterItGetsNoUsingDeclaration(string body, string keys) =>
        await Assert.That(await OfferedIn(body)).IsEqualTo(keys);

    // A lambda, an anonymous method, and a local function can run more than once.
    [Test]
    public async Task ACallInAFunctionInTheMemberGetsNoField()
    {
        const string source =
            """
            using System;
            using SodaFlow;

            public sealed class Sample
            {
                public Action Start(StreamSink<int> clicks)
                {
                    Action first = () =>
                    {
                        clicks.Listen(static _ => { });
                        clicks.Send(1);
                    };

                    Action second = delegate
                    {
                        clicks.Listen(static _ => { });
                        clicks.Send(1);
                    };

                    void Third()
                    {
                        clicks.Listen(static _ => { });
                        clicks.Send(1);
                    }

                    return first + second + Third;
                }
            }
            """;

        await Assert.That(await Offered(source: source, at: 0)).IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);
        await Assert.That(await Offered(source: source, at: 1)).IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);
        await Assert.That(await Offered(source: source, at: 2)).IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);
    }

    // A field cannot name the type parameter of a method. Each result here is a status whose type
    // names the T of the method.
    [Test]
    public async Task AStatusThatNamesATypeParameterOfTheMethodGetsNoField()
    {
        const string source =
            """
            using System;
            using System.Threading.Tasks;
            using SodaFlow;
            using SodaFlow.Async;

            public sealed class Sample
            {
                public void Map<T>(StreamSink<T> searches, StreamSink<int> results, StreamSink<Exception> errors)
                {
                    searches.MapAsync(
                        results: results,
                        errors: errors,
                        handleException: static _ => { },
                        operation: static (_, factory, _) => Task.FromResult(factory.FromValue(1)),
                        strategy: AsyncConcurrencyStrategy.SwitchLatest());
                    searches.Send(default!);
                }

                public void Listen<T>(StreamSink<T> saves)
                {
                    saves.ListenAsync(
                        handleException: static _ => { },
                        handler: static (_, _) => Task.CompletedTask,
                        strategy: AsyncConcurrencyStrategy.Parallel());
                    saves.Send(default!);
                }

                public void Declare<T>(StreamSink<T> saves)
                {
                    var status = saves.ListenAsync(
                        handleException: static _ => { },
                        handler: static (_, _) => Task.CompletedTask,
                        strategy: AsyncConcurrencyStrategy.Parallel());
                    saves.Send(default!);
                }

                public void DeclareWithAType<T>(StreamSink<T> saves)
                {
                    AsyncListenStatus<T> status = saves.ListenAsync(
                        handleException: static _ => { },
                        handler: static (_, _) => Task.CompletedTask,
                        strategy: AsyncConcurrencyStrategy.Parallel());
                    saves.Send(default!);
                }
            }
            """;

        await Assert.That(await Offered(source: source, at: 0)).IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);
        await Assert.That(await Offered(source: source, at: 1)).IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);
        await Assert.That(await Offered(source: source, at: 2)).IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);
        await Assert.That(await Offered(source: source, at: 3)).IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);
    }

    // The type parameter of a class exists in each member of the class, thus a field can name it.
    [Test]
    public async Task AStatusThatNamesATypeParameterOfTheClassGetsAField()
    {
        string fixedText =
            await Fixed(
                source:
                """
                using System.Threading.Tasks;
                using SodaFlow;
                using SodaFlow.Async;

                public sealed class Sample<T>
                {
                    public void Start(StreamSink<T> saves)
                    {
                        saves.ListenAsync(
                            handleException: static _ => { },
                            handler: static (_, _) => Task.CompletedTask,
                            strategy: AsyncConcurrencyStrategy.Parallel());
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.FieldKey);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                using System.Threading.Tasks;
                using SodaFlow;
                using SodaFlow.Async;

                public sealed class Sample<T>
                {
                    private AsyncListenStatus<T>? savesStatus;

                    public void Start(StreamSink<T> saves)
                    {
                        savesStatus = saves.ListenAsync(
                            handleException: static _ => { },
                            handler: static (_, _) => Task.CompletedTask,
                            strategy: AsyncConcurrencyStrategy.Parallel());
                    }
                }
                """);
    }

    [Test]
    public async Task AStructGetsNoField() =>
        await Assert.That(
                await Offered(
                    """
                    using SodaFlow;

                    public struct Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            clicks.Listen(static _ => { });
                            clicks.Send(1);
                        }
                    }
                    """))
            .IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);

    [Test]
    public async Task AStatementOutsideABlockGetsNoUsingDeclaration() =>
        await Assert.That(
                await Offered(
                    source:
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks, int mode)
                        {
                            if (mode == 0)
                                clicks.Listen(static _ => { });

                            switch (mode)
                            {
                                case 1:
                                    clicks.Listen(static _ => { });
                                    break;
                            }
                        }
                    }
                    """,
                    at: 0))
            .IsEquivalentTo([DroppedListenerCodeFixProvider.FieldKey]);

    [Test]
    public async Task ACaseOfASwitchGetsNoUsingDeclaration() =>
        await Assert.That(
                await Offered(
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks, int mode)
                        {
                            switch (mode)
                            {
                                case 1:
                                    clicks.Listen(static _ => { });
                                    break;
                            }
                        }
                    }
                    """))
            .IsEquivalentTo([DroppedListenerCodeFixProvider.FieldKey]);

    [Test]
    public async Task CSharp7GetsNoUsingDeclaration() =>
        await Assert.That(
                await Offered(
                    source:
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            clicks.Listen(_ => { });
                        }
                    }
                    """,
                    version: LanguageVersion.CSharp7_3))
            .IsEquivalentTo([DroppedListenerCodeFixProvider.FieldKey]);

    [Test]
    public async Task ARecordClassGetsAFieldAndARecordStructDoesNot()
    {
        await Assert.That(
                await Offered(
                    """
                    using SodaFlow;

                    public sealed record Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            clicks.Listen(static _ => { });
                            clicks.Send(1);
                        }
                    }
                    """))
            .IsEquivalentTo([DroppedListenerCodeFixProvider.FieldKey, DroppedListenerCodeFixProvider.UsingKey]);

        await Assert.That(
                await Offered(
                    """
                    using SodaFlow;

                    public record struct Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            clicks.Listen(static _ => { });
                            clicks.Send(1);
                        }
                    }
                    """))
            .IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);
    }

    [Test]
    public async Task AStaticLocalFunctionGetsNoField() =>
        await Assert.That(
                await Offered(
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            static void Go(StreamSink<int> s)
                            {
                                s.Listen(static _ => { });
                                s.Send(1);
                            }

                            Go(clicks);
                        }
                    }
                    """))
            .IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);

    [Test]
    public async Task TheInitializerOfAFieldGetsNoField() =>
        await Assert.That(
                await Offered(
                    """
                    using System;
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public readonly Action<StreamSink<int>> Start = clicks =>
                        {
                            clicks.Listen(static _ => { });
                            clicks.Send(1);
                        };
                    }
                    """))
            .IsEquivalentTo([DroppedListenerCodeFixProvider.UsingKey]);

    [Test]
    public async Task TheNameOfTheFieldDropsThePrefixOfTheReceiver()
    {
        string fixedText =
            await Fixed(
                source:
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private readonly StreamSink<int> _clicks = Stream.CreateSink<int>();
                    private readonly StreamSink<int> m_taps = Stream.CreateSink<int>();

                    public void Start()
                    {
                        _clicks.Listen(static _ => { });
                        m_taps.Listen(static _ => { });
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.FieldKey);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private readonly StreamSink<int> _clicks = Stream.CreateSink<int>();
                    private readonly StreamSink<int> m_taps = Stream.CreateSink<int>();
                    private IListener? clicksListener;

                    public void Start()
                    {
                        clicksListener = _clicks.Listen(static _ => { });
                        m_taps.Listen(static _ => { });
                    }
                }
                """);

        await Assert.That(
                await Fixed(
                    source:
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        private readonly StreamSink<int> m_taps = Stream.CreateSink<int>();

                        public void Start()
                        {
                            m_taps.Listen(static _ => { });
                            m_taps.Send(1);
                        }
                    }
                    """,
                    key: DroppedListenerCodeFixProvider.UsingKey))
            .Contains("using var tapsListener = m_taps.Listen(");
    }

    [Test]
    public async Task ALocalNamedUnderscoreGivesTheFieldTheNameOfTheReceiver() =>
        await Assert.That(
                await Fixed(
                    source:
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            var _ = clicks.Listen(static _ => { });
                        }
                    }
                    """,
                    key: DroppedListenerCodeFixProvider.FieldKey))
            .Contains("clicksListener = clicks.Listen(");

    [Test]
    public async Task TheNamesOfABaseClassAndOfAFieldAreTaken()
    {
        await Assert.That(
                await Fixed(
                    source:
                    """
                    using SodaFlow;

                    public class Base
                    {
                        protected int clicksListener => 0;
                    }

                    public sealed class Sample : Base
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            clicks.Listen(static _ => { });
                            clicks.Send(1);
                        }
                    }
                    """,
                    key: DroppedListenerCodeFixProvider.FieldKey))
            .Contains("clicksListener2 = clicks.Listen(");

        await Assert.That(
                await Fixed(
                    source:
                    """
                    using SodaFlow;

                    public class Base
                    {
                        protected int clicksListener => 0;
                    }

                    public sealed class Sample : Base
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            clicks.Listen(static _ => { });
                            clicks.Send(1);
                        }
                    }
                    """,
                    key: DroppedListenerCodeFixProvider.UsingKey))
            .Contains("using var clicksListener2 = clicks.Listen(");
    }

    // The first fix adds the field. The second fix is in a method whose local has the same name.
    [Test]
    public async Task TwoMethodsWhoseLocalsHaveOneNameGetTwoFields()
    {
        string first =
            await Fixed(
                source:
                """
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        var listener = clicks.Listen(static _ => { });
                    }

                    public void StartAgain(StreamSink<int> clicks)
                    {
                        var listener = clicks.Listen(static _ => { });
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.FieldKey);

        await Assert.That(await Fixed(source: first, key: DroppedListenerCodeFixProvider.FieldKey))
            .IsEqualTo(
                """
                using SodaFlow;

                public sealed class Sample
                {
                    private IListener? listener;
                    private IListener? listener2;

                    public void Start(StreamSink<int> clicks)
                    {
                        listener = clicks.Listen(static _ => { });
                    }

                    public void StartAgain(StreamSink<int> clicks)
                    {
                        listener2 = clicks.Listen(static _ => { });
                    }
                }
                """);
    }

    // The local has the name of a method, of a member of the base class, of the type parameter of the class, of a
    // parameter of the class, and of the class.
    [Test]
    [Arguments("public sealed class Sample { public static void held() { }")]
    [Arguments("public class Base { protected int held => 0; } public sealed class Sample : Base {")]
    [Arguments("public sealed class Sample<held> {")]
    [Arguments("public sealed class Sample(int held) { public int Value => held;")]
    [Arguments("public sealed class held {")]
    public async Task AFieldDoesNotTakeANameOfTheClassFromALocal(string start)
    {
        string source =
            $$"""
              using SodaFlow;

              {{start}}
                  public void Start(StreamSink<int> clicks)
                  {
                      IListener held;
                      held = clicks.Listen(static _ => { });
                  }

                  public void StartAgain(StreamSink<int> clicks)
                  {
                      var held = clicks.Listen(static _ => { });
                  }
              }
              """;

        await Assert.That(await Fixed(source: source, key: DroppedListenerCodeFixProvider.FieldKey))
            .Contains("held2 = clicks.Listen(");

        await Assert.That(await Fixed(source: source, key: DroppedListenerCodeFixProvider.FieldKey, at: 1))
            .Contains("held2 = clicks.Listen(");
    }

    [Test]
    public async Task ALocalOfATypeThatIsNotDisposableGetsNoUsingDeclaration()
    {
        const string source =
            """
            using SodaFlow;

            public sealed class Sample
            {
                public void Start(StreamSink<int> clicks)
                {
                    object held = clicks.Listen(static _ => { });
                }
            }
            """;

        await Assert.That(await Offered(source)).IsEquivalentTo([DroppedListenerCodeFixProvider.FieldKey]);

        await Assert.That(await Fixed(source: source, key: DroppedListenerCodeFixProvider.FieldKey))
            .Contains("private object? held;");
    }

    [Test]
    public async Task ALocalThatTheCodeUsesBeforeKeepsItsDeclaration()
    {
        string fixedText =
            await Fixed(
                source:
                """
                using System;
                using SodaFlow;

                public sealed class Sample
                {
                    public void Start(StreamSink<int> clicks)
                    {
                        IListener? listener = null;
                        GC.KeepAlive(listener);
                        listener = clicks.Listen(static _ => { });
                    }
                }
                """,
                key: DroppedListenerCodeFixProvider.FieldKey);

        await Assert.That(fixedText)
            .IsEqualTo(
                """
                using System;
                using SodaFlow;

                public sealed class Sample
                {
                    private IListener? listener2;

                    public void Start(StreamSink<int> clicks)
                    {
                        IListener? listener = null;
                        GC.KeepAlive(listener);
                        listener2 = clicks.Listen(static _ => { });
                    }
                }
                """);
    }

    [Test]
    public async Task ADeclarationOfTwoLocalsGetsNeitherFix() =>
        await Assert.That(
                await Offered(
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            IListener first = clicks.Listen(static _ => { }), second = clicks.Listen(static _ => { });
                        }
                    }
                    """))
            .IsEmpty();

    [Test]
    public async Task AUsingLocalDoesNotTakeTheNameOfALaterLocal() =>
        await Assert.That(
                await Fixed(
                    source:
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            clicks.Listen(static _ => { });

                            if (clicks != null)
                            {
                                int clicksListener = 1;
                                clicks.Send(clicksListener);
                            }
                        }
                    }
                    """,
                    key: DroppedListenerCodeFixProvider.UsingKey))
            .Contains("using var clicksListener2 = clicks.Listen(");

    [Test]
    public async Task ADeclarationWhoseLocalIsSetAgainGetsNeitherFix() =>
        await Assert.That(
                await Offered(
                    """
                    using SodaFlow;

                    public sealed class Sample
                    {
                        public void Start(StreamSink<int> clicks)
                        {
                            IListener listener = clicks.Listen(static _ => { });
                            listener = clicks.Listen(static _ => { });
                            listener.Dispose();
                        }
                    }
                    """))
            .IsEmpty();

    /// <summary>
    ///     Each fix that the provider offers for a report in the listener shapes
    ///     compiles, and the rule does not report the fixed call.
    /// </summary>
    [Test]
    public async Task EachFixOfTheShapesCompilesAndClearsItsReport()
    {
        string source = await File.ReadAllTextAsync(Path.Combine(path1: AppContext.BaseDirectory, path2: "ListenerShapes.cs"));
        SyntaxNode root = await CSharpSyntaxTree.ParseText(source).GetRootAsync();

        // The call is the last code of most shapes, and the provider offers no using fix there. Thus, each shape gets a
        // statement at its end.
        SyntaxNode longer =
            root.ReplaceNodes(
                nodes: root.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(static method => method.Body != null),
                computeReplacementNode: static (_, method) =>
                    method.AddBodyStatements(SyntaxFactory.ParseStatement("GC.Collect();")));

        await Assert.That(await Offers(longer.ToFullString())).IsNotEmpty();
    }

    // The fixes that the provider offers for each report on the sample. The harness applies and
    // checks each one.
    private static Task<IReadOnlyList<CodeFixHarness.Offer>> Offers(
        string source,
        LanguageVersion languageVersion = LanguageVersion.Preview) =>
        CodeFixHarness.Offers(
            analyzer: new ListenerAnalyzer(),
            provider: new DroppedListenerCodeFixProvider(),
            source: source,
            libraries: ShapeLibraries,
            languageVersion: languageVersion);

    // The keys of the fixes for one report.
    private static async Task<IReadOnlyList<string>> Offered(
        string source,
        LanguageVersion version = LanguageVersion.Preview,
        int at = 0) =>
        [
            .. (await Offers(source: source, languageVersion: version))
                .Where(offer => offer.Report == at)
                .Select(static offer => offer.Key ?? string.Empty)
        ];

    // The keys of the fixes for the first report in the body of a method.
    private static async Task<string> OfferedIn(string body) =>
        string.Join(
            separator: ' ',
            values: await Offered(
                $$"""
                  using SodaFlow;

                  public sealed class Sample
                  {
                      public void Start(StreamSink<int> clicks, int count)
                      {
                          {{body}}
                      }
                  }
                  """));

    // The sample after one change of the CodeFixProvider for one report, with the line ends of the samples.
    private static async Task<string> Fixed(string source, string key, int at = 0) =>
        ((await Offers(source)).FirstOrDefault(offer => offer.Report == at && offer.Key == key)
         ?? throw new InvalidOperationException($"The provider offers no fix {key}."))
        .Result.Replace(oldValue: "\r\n", newValue: "\n");
}
