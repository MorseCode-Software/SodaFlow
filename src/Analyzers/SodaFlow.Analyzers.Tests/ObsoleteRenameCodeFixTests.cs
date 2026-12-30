using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SodaFlow.Analyzers.CodeFixes;
using SodaFlow.Async;
using SodaFlow.Collections;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Analyzers.Tests;

/// <summary>
///     Applies the fix of <see cref="ObsoleteRenameCodeFixProvider" /> to the
///     compiler's CS0618 on a sample, and checks each row of
///     <see cref="MemberRenames" /> against the libraries.
/// </summary>
internal sealed class ObsoleteRenameCodeFixTests
{
    private static readonly Assembly[] Libraries =
    [
        typeof(Cell<>).Assembly,
        typeof(CellExtensionMethods).Assembly,
        typeof(Unit).Assembly,
        typeof(AsyncMapStatus).Assembly,
        typeof(AsyncStreamExtensions).Assembly,
        typeof(ReactiveCollection<,,>).Assembly,
        typeof(CollectionFoldExtensionMethods).Assembly
    ];

    [Test]
    public async Task AnObsoleteNameOfAMaybeBecomesTheNewName() =>
        await Assert.That(
                await Fixed(
                    """
                    using System.Threading.Tasks;
                    using SodaFlow.Functional;

                    public static class Sample
                    {
                        public static Task Run(Maybe<int> maybe) =>
                            maybe.MatchAsyncVoid(
                                onSome: static _ => Task.CompletedTask,
                                onNone: static () => Task.CompletedTask);
                    }
                    """))
            .IsEqualTo(
                """
                using System.Threading.Tasks;
                using SodaFlow.Functional;

                public static class Sample
                {
                    public static Task Run(Maybe<int> maybe) =>
                        maybe.MatchVoidAsync(
                            onSome: static _ => Task.CompletedTask,
                            onNone: static () => Task.CompletedTask);
                }
                """);

    // A call through an interface binds to the member of the interface, which has a row of its own.
    [Test]
    public async Task AnObsoleteNameOfAnInterfaceBecomesTheNewName() =>
        await Assert.That(
                await Fixed(
                    """
                    using System.Threading.Tasks;
                    using SodaFlow.Functional;

                    public static class Sample
                    {
                        public static Task Run(IEitherOfTwo either) =>
                            either.MatchAsyncVoid(
                                onFirst: static _ => Task.CompletedTask,
                                onSecond: static _ => Task.CompletedTask);
                    }
                    """))
            .Contains("either.MatchVoidAsync(\n");

    [Test]
    public async Task AnObsoleteNameOfAnEitherBecomesTheNewName() =>
        await Assert.That(
                await Fixed(
                    """
                    using System.Threading.Tasks;
                    using SodaFlow.Functional;

                    public static class Sample
                    {
                        public static Task Run(Either<int, string> either) =>
                            either.MatchAsyncVoid(
                                onFirst: static _ => Task.CompletedTask,
                                onSecond: static _ => Task.CompletedTask);
                    }
                    """))
            .Contains("either.MatchVoidAsync(\n");

    // A method group is a use of the name too.
    [Test]
    public async Task AnObsoleteNameInAMethodGroupBecomesTheNewName() =>
        await Assert.That(
                await Fixed(
                    """
                    using System;
                    using System.Threading.Tasks;
                    using SodaFlow.Functional;

                    public static class Sample
                    {
                        public static Func<Func<int, Task>, Func<Task>, Task> Run(Maybe<int> maybe) =>
                            maybe.MatchAsyncVoid;
                    }
                    """))
            .Contains("    maybe.MatchVoidAsync;");

    // The provider does not touch an obsolete member of other code.
    // The row names AsyncListenStatus, which declares IsRunning, and the call goes through the
    // derived type. IsRunningCell updates less often, and the title says so.
    [Test]
    public async Task AnObsoleteNameThroughADerivedTypeBecomesTheNewName()
    {
        IReadOnlyList<CodeFixHarness.Offer> offers =
            await Offers(
                """
            using SodaFlow;
            using SodaFlow.Async;

            public static class Sample
            {
                public static Cell<bool> Run(AsyncListenStatus<int> status) => status.IsRunning;
            }
            """);

        await Assert.That(offers.Select(static offer => offer.Title)).IsEquivalentTo(["Use IsRunningCell (updates only when the value changes)"]);
        await Assert.That(offers[0].Result).Contains("=> status.IsRunningCell;");
    }

    [Test]
    public async Task AnObsoleteNameOfACollectionBecomesTheNewName()
    {
        IReadOnlyList<CodeFixHarness.Offer> offers =
            await Offers(
                """
            using System.Collections.Generic;
            using SodaFlow;
            using SodaFlow.Collections;

            public static class Sample
            {
                public static Cell<IReadOnlyList<int>> Run(MappedItems<int> mapped) => mapped.Items;
            }
            """);

        await Assert.That(offers.Select(static offer => offer.Title)).IsEquivalentTo(["Use ItemsCell"]);
        await Assert.That(offers[0].Result).Contains("=> mapped.ItemsCell;");
    }

    // An extension method: the symbol of the call names its static class, which has the row.
    [Test]
    public async Task AnObsoleteNameOfAnExtensionMethodBecomesTheNewName()
    {
        IReadOnlyList<CodeFixHarness.Offer> offers =
            await Offers(
                """
            using SodaFlow;
            using SodaFlow.Collections;

            public static class Sample
            {
                public static Cell<int> Run(ReactiveCollection<int, int, int> items) =>
                    items.Fold(
                        select: static (_, state) => state,
                        zero: 0,
                        add: static (a, b) => a + b,
                        subtract: static (a, b) => a - b);

                public static Cell<int> Count(ReactiveCollection<int, int, int> items) =>
                    items.FoldByIdentity(
                        select: static _ => 1,
                        zero: 0,
                        add: static (a, b) => a + b,
                        subtract: static (a, b) => a - b);
            }
            """);

        await Assert.That(offers.Select(static offer => offer.Title))
            .IsEquivalentTo(["Use UnorderedFold", "Use UnorderedFoldByIdentity"]);

        await Assert.That(offers[0].Result).Contains("items.UnorderedFold(\n");
        await Assert.That(offers[1].Result).Contains("items.UnorderedFoldByIdentity(\n");
    }

    [Test]
    public async Task AnObsoleteMemberOfOtherCodeGetsNoFix() =>
        await Assert.That(
                await Offers(
                    """
                    using System;

                    public static class Sample
                    {
                        [Obsolete("Use New.")]
                        public static void MatchAsyncVoid()
                        {
                        }

                        public static void New()
                        {
                        }

                        public static void Run() => MatchAsyncVoid();
                    }
                    """))
            .IsEmpty();

    [Test]
    public async Task TheFixOfAllRenamesEachCall()
    {
        (string text, int left) =
            await CodeFixHarness.CompilerFixAll(
                provider: new ObsoleteRenameCodeFixProvider(),
                source:
                """
            using System.Threading.Tasks;
            using SodaFlow.Functional;

            public static class Sample
            {
                public static async Task Run(Maybe<int> maybe, IMaybe untyped, Either<int, string> either)
                {
                    await maybe.MatchAsyncVoid(
                        onSome: static _ => Task.CompletedTask,
                        onNone: static () => Task.CompletedTask);
                    await untyped.MatchAsyncVoid(
                        onSome: static _ => Task.CompletedTask,
                        onNone: static () => Task.CompletedTask);
                    await either.MatchAsyncVoid(
                        onFirst: static _ => Task.CompletedTask,
                        onSecond: static _ => Task.CompletedTask);
                }
            }
            """,
                libraries: Libraries,
                diagnosticId: ObsoleteRenameCodeFixProvider.DiagnosticId,
                equivalenceKey: ObsoleteRenameCodeFixProvider.Key);

        await Assert.That(left).IsEqualTo(0);
        await Assert.That(text.Contains("MatchAsyncVoid")).IsFalse();
        await Assert.That(text.Split("MatchVoidAsync").Length - 1).IsEqualTo(3);
    }

    // Each row names a type of the libraries, an old member with the attribute Obsolete, and a new
    // member. A row for a release that is not out yet fails here until its members exist.
    [Test]
    public async Task EachRowNamesAnObsoleteMemberAndItsReplacement()
    {
        CSharpCompilation compilation =
            AnalyzerHarness.Compile(source: string.Empty, libraries: Libraries, assemblyName: "Rows");

        string[] wrong =
        [
            .. MemberRenames.All
                .Where(row => !IsAnObsoleteRename(compilation: compilation, row: row))
                .Select(static row => $"{row.Type}.{row.OldName} -> {row.NewName}")
        ];

        await Assert.That(wrong).IsEmpty();
        await Assert.That(MemberRenames.All.Count).IsEqualTo(23);
    }

    // The type of the row is in the libraries, its old member is obsolete, and its new member is there.
    private static bool IsAnObsoleteRename(Compilation compilation, MemberRename row)
    {
        INamedTypeSymbol? type = compilation.GetTypeByMetadataName(row.Type);
        ISymbol[] old = type == null ? [] : [.. type.GetMembers(row.OldName)];

        return type != null
               && old.Length > 0
               && old.All(static member =>
                   member.GetAttributes().Any(static a => a.AttributeClass?.Name == "ObsoleteAttribute"))
               && !type.GetMembers(row.NewName).IsEmpty;
    }

    private static Task<IReadOnlyList<CodeFixHarness.Offer>> Offers(string source) =>
        CodeFixHarness.CompilerOffers(
            provider: new ObsoleteRenameCodeFixProvider(),
            source: source,
            libraries: Libraries,
            diagnosticId: ObsoleteRenameCodeFixProvider.DiagnosticId);

    // The sample after the one fix that the provider offers, with the line ends of the samples.
    private static async Task<string> Fixed(string source)
    {
        IReadOnlyList<CodeFixHarness.Offer> offers = await Offers(source);

        await Assert.That(offers.Count).IsEqualTo(1);
        await Assert.That(offers[0].Title).IsEqualTo("Use MatchVoidAsync");
        await Assert.That(offers[0].Key).IsEqualTo(ObsoleteRenameCodeFixProvider.Key);

        return offers[0].Result.Replace(oldValue: "\r\n", newValue: "\n");
    }
}
