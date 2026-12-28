using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SodaFlow.Analyzers.CodeFixes;
using SodaFlow.Async;
using SodaFlow.Bindable.ObjectModel;
using SodaFlow.Collections;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Analyzers.Tests;

/// <summary>
///     Applies the fix of <see cref="RenamedArgumentCodeFixProvider" /> to the
///     compiler's errors for an argument name that a release changed, and checks
///     each row of <see cref="ArgumentRenames" /> against the libraries.
/// </summary>
internal sealed class RenamedArgumentCodeFixTests
{
    private static readonly Assembly[] Libraries =
    [
        typeof(Cell<>).Assembly,
        typeof(CellExtensionMethods).Assembly,
        typeof(Unit).Assembly,
        typeof(AsyncMapStatus).Assembly,
        typeof(AsyncStreamExtensions).Assembly,
        typeof(ReactiveCollection).Assembly,
        typeof(BindableFactory).Assembly,
        typeof(IBindableFactory).Assembly
    ];

    private static readonly string[] Ids =
    [
        RenamedArgumentCodeFixProvider.NoSuchParameterId,
        RenamedArgumentCodeFixProvider.CannotConvertId,
        RenamedArgumentCodeFixProvider.CannotInferId
    ];

    // A row of the table: the parameters of Merge of three streams are words since 7.0.0.
    [Test]
    public async Task AnArgumentThatTheTableRenamesGetsItsNewName() =>
        await Assert.That(
                await Fixed(
                    source: """
                    using SodaFlow;

                    public static class Sample
                    {
                        public static void Run(Stream<int> a, Stream<int> b, Stream<int> c) =>
                            _ = a.Merge(stream2: b, s3: c);
                    }
                    """,
                    title: "Rename the argument s3 to stream3"))
            .Contains("a.Merge(stream2: b, stream3: c)");

    // The compiler reports one wrong argument for each call. One fix renames each one.
    [Test]
    public async Task OneFixRenamesEachArgumentOfTheCall() =>
        await Assert.That(
                await Fixed(
                    source: """
                    using SodaFlow;

                    public static class Sample
                    {
                        public static void Run(Stream<int> a, Stream<int> b, Stream<int> c, Stream<int> d) =>
                            _ = a.Merge(s2: b, s3: c, s4: d);
                    }
                    """,
                    title: "Rename the arguments that SodaFlow renamed"))
            .Contains("a.Merge(stream2: b, stream3: c, stream4: d)");

    // The rule of 6.0: the letter of a cell became the word, and its number stayed.
    [Test]
    public async Task TheLetterOfACellBecomesTheWord() =>
        await Assert.That(
                await Fixed(
                    source: """
                    using SodaFlow;

                    public static class Sample
                    {
                        public static Cell<int> Run(Cell<int> total, Cell<int> rate) =>
                            total.Lift(c2: rate, f: static (x, y) => x * y);
                    }
                    """,
                    title: "Rename the argument c2 to cell2"))
            .Contains("total.Lift(cell2: rate, f:");

    [Test]
    public async Task TheValueOfASendIsValue() =>
        await Assert.That(
                await Fixed(
                    source: """
                    using SodaFlow;

                    public static class Sample
                    {
                        public static void Run(StreamSink<int> sink) => sink.Send(a: 3);
                    }
                    """,
                    title: "Rename the argument a to value"))
            .Contains("sink.Send(value: 3)");

    // Another overload still has the old name, thus the compiler gives CS1503 and not CS1739. The
    // argument is a cell, which fits the parameter with the new name.
    [Test]
    public async Task ACellForTheOldNameOfAnotherOverloadGetsTheNewName() =>
        await Assert.That(
                await Fixed(
                    source: """
                    using System.Threading.Tasks;
                    using SodaFlow;
                    using SodaFlow.Async;

                    public static class Sample
                    {
                        public static Task Run(AsyncListenStatus<int> status, Cell<int> numbers) =>
                            status.Execute(value: numbers);
                    }
                    """,
                    title: "Rename the argument value to valueCell"))
            .Contains("status.Execute(valueCell: numbers)");

    // The argument does not fit the parameter with the new name, thus the fix does not rename it.
    [Test]
    public async Task AnArgumentThatFitsNoParameterGetsNoFix() =>
        await Assert.That(
                await Offers(
                    """
                    using System.Threading.Tasks;
                    using SodaFlow.Async;

                    public static class Sample
                    {
                        public static Task Run(AsyncListenStatus<int> status) => status.Execute(value: "3");
                    }
                    """))
            .IsEmpty();

    // The rule of 6.0 is for a method of SodaFlow only.
    [Test]
    public async Task AMethodOfOtherCodeGetsNoFix() =>
        await Assert.That(
                await Offers(
                    """
                    public static class Sample
                    {
                        public static int Add(int stream, int stream2) => stream + stream2;

                        public static int Run() => Add(stream: 1, s2: 2);
                    }
                    """))
            .IsEmpty();

    // The compiler does not bind the lambda in a call with an error, thus it does not report the
    // call inside. The fix of all compiles again after each round.
    [Test]
    public async Task TheFixOfAllRenamesTheCallsInALambdaOfACallWithAnError()
    {
        (string text, int left) =
            await CodeFixHarness.CompilerFixAll(
                provider: new RenamedArgumentCodeFixProvider(),
                source:
                """
            using SodaFlow;

            public static class Sample
            {
                public static Stream<int> Run(Stream<int> a, Stream<int> b, Stream<int> c, Stream<int> d) =>
                    a.Merge(
                        s2: b.Map(x =>
                        {
                            _ = c.Merge(s2: d, f: static (p, q) => p + q);

                            return x;
                        }),
                        f: static (p, q) => p + q);
            }
            """,
                libraries: Libraries,
                equivalenceKey: RenamedArgumentCodeFixProvider.Key,
                diagnosticIds: Ids);

        await Assert.That(left).IsEqualTo(0);
        await Assert.That(text.Contains("s2:")).IsFalse();
        await Assert.That(text.Split("stream2:").Length - 1).IsEqualTo(2);
    }

    // Each row names a method of the libraries with a parameter that has the new name.
    [Test]
    public async Task EachRowNamesAMethodWithTheNewParameter()
    {
        CSharpCompilation compilation =
            AnalyzerHarness.Compile(source: string.Empty, libraries: Libraries, assemblyName: "Rows");

        string[] wrong =
        [
            .. ArgumentRenames.All
                .Where(row => !HasTheNewParameter(compilation: compilation, row: row))
                .Select(static row => $"{row.Type}.{row.Method}({row.OldName} -> {row.NewName})")
        ];

        await Assert.That(wrong).IsEmpty();
    }

    private static bool HasTheNewParameter(Compilation compilation, ArgumentRename row) =>
        compilation.GetTypeByMetadataName(row.Type) is { } type
        && type.GetMembers(row.Method)
            .OfType<IMethodSymbol>()
            .Any(method => method.Parameters.Any(parameter => parameter.Name == row.NewName));

    private static Task<IReadOnlyList<CodeFixHarness.Offer>> Offers(string source) =>
        CodeFixHarness.CompilerOffers(
            provider: new RenamedArgumentCodeFixProvider(),
            source: source,
            libraries: Libraries,
            diagnosticIds: Ids);

    // The sample after the one fix that the provider offers, with the line ends of the samples.
    private static async Task<string> Fixed(string source, string title)
    {
        IReadOnlyList<CodeFixHarness.Offer> offers = await Offers(source);

        await Assert.That(offers.Select(static offer => offer.Title).Distinct()).IsEquivalentTo([title]);
        await Assert.That(offers[0].Key).IsEqualTo(RenamedArgumentCodeFixProvider.Key);

        return offers[0].Result.Replace(oldValue: "\r\n", newValue: "\n");
    }
}
