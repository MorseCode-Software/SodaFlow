using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using SodaFlow.Analyzers.CodeFixes;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Analyzers.Tests;

/// <summary>
///     Applies the fix of <see cref="SendInACallbackCodeFixProvider" /> to a
///     sample through <see cref="CodeFixHarness" />.
/// </summary>
internal sealed class CallbackCodeFixTests
{
    private static readonly Assembly[] Libraries =
        [typeof(Cell<>).Assembly, typeof(CellExtensionMethods).Assembly, typeof(Unit).Assembly];

    [Test]
    public async Task TheProviderFixesTheRuleOfTheCallbackAnalyzer()
    {
        await Assert.That(SendInACallbackCodeFixProvider.DiagnosticId).IsEqualTo(Diagnostics.SendInACallback.Id);

        await Assert.That(new SendInACallbackCodeFixProvider().FixableDiagnosticIds)
            .IsEquivalentTo([Diagnostics.SendInACallback.Id]);
    }

    [Test]
    [Arguments("x => b.Send(x)", "x => Transaction.Post(() => b.Send(x))")]
    [Arguments("static x => Sink.Send(x)", "static x => Transaction.Post(() => Sink.Send(x))")]
    [Arguments("x => { if (x > 0) b.Send(x); }", "x => { if (x > 0) Transaction.Post(() => b.Send(x)); }")]
    [Arguments("x => maybe?.Send(x)", "x => Transaction.Post(() => maybe?.Send(x))")]
    public async Task ASendGoesIntoAPost(string handler, string expected)
    {
        CodeFixHarness.Offer offer = (await Offers(Source(usings: string.Empty, handler: handler))).Single();

        await Assert.That(offer.Title).IsEqualTo("Send after the transaction with 'Transaction.Post'");
        await Assert.That(offer.Key).IsEqualTo(SendInACallbackCodeFixProvider.PostKey);
        await Assert.That(offer.Result).Contains($"a.Listen({expected});");
    }

    [Test]
    public async Task AMethodGroupGetsNoFix() =>
        await Assert.That(await Offers(Source(usings: string.Empty, handler: "b.Send"))).IsEmpty();

    // The name Transaction is of a different type in this file.
    [Test]
    public async Task AFileWithADifferentTransactionGetsTheFullName() =>
        await Assert.That(
                (await Offers(
                    Source(usings: "using Transaction = System.Transactions.Transaction;", handler: "x => b.Send(x)")))
                .Single()
                .Result)
            .Contains("SodaFlow.Transaction.Post(() => b.Send(x))");

    /// <summary>Each fix of the shapes compiles, and the rule does not report the fixed call.</summary>
    [Test]
    public async Task EachFixOfTheShapesCompilesAndClearsItsReport() =>
        await Assert.That(
                await Offers(
                    await File.ReadAllTextAsync(
                        Path.Combine(path1: AppContext.BaseDirectory, path2: "CallbackShapes.cs"))))
            .IsNotEmpty();

    private static string Source(string usings, string handler) =>
        $$"""
          using SodaFlow;
          {{usings}}

          public static class Sample
          {
              private static readonly StreamSink<int> Sink = Stream.CreateSink<int>();

              public static IListener Start(StreamSink<int> a, StreamSink<int> b, StreamSink<int>? maybe) =>
                  a.Listen({{handler}});
          }
          """;

    private static Task<IReadOnlyList<CodeFixHarness.Offer>> Offers(string source) =>
        CodeFixHarness.Offers(
            analyzer: new CallbackAnalyzer(),
            provider: new SendInACallbackCodeFixProvider(),
            source: source,
            libraries: Libraries);
}
