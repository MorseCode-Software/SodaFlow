using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Analyzers.Tests;

/// <summary>
///     Runs <see cref="CallbackAnalyzer" /> over the callback shapes, and checks
///     that it reports each line that the shapes mark and no other line. Then
///     runs each shape: a shape with a mark throws, and each other shape does
///     not.
/// </summary>
internal sealed class CallbackAnalyzerTests
{
    private const string Mark = "// SF2002";

    private const string ShapesType = "SodaFlow.Analyzers.CallbackShapes.CallbackShapes";

    private static readonly Assembly[] Libraries =
        [typeof(Cell<>).Assembly, typeof(CellExtensionMethods).Assembly, typeof(Unit).Assembly];

    [Test]
    public async Task TheRuleReportsEachMarkedSendAndNoOther()
    {
        string source = await ReadShapes();
        string[] lines = source.Split('\n');

        IReadOnlyList<string> marked =
        [
            .. Enumerable.Range(start: 0, count: lines.Length)
                .Where(index => IsMarked(lines[index]))
                .Select(static index => $"SF2002 at line {index + 1}")
        ];

        await Assert.That(marked).IsNotEmpty();

        await Assert.That(
                (await Reports(source)).Select(static report =>
                    $"{report.Id} at line {report.Location.GetLineSpan().StartLinePosition.Line + 1}"))
            .IsEquivalentTo(marked);
    }

    [Test]
    public async Task EachMarkedShapeThrowsAndNoOther()
    {
        string source = await ReadShapes();

        IReadOnlyList<string> marked =
        [
            .. (await CSharpSyntaxTree.ParseText(source).GetRootAsync())
                .DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(static method => method.ToFullString().Split('\n').Any(IsMarked))
                .Select(static method => method.Identifier.ValueText)
        ];

        Type shapes =
            AnalyzerHarness.Load(compilation: Compile(source), images: []).GetType(ShapesType)
            ?? throw new InvalidOperationException($"The sample has no {ShapesType}.");

        List<string> threw = [];

        foreach (MethodInfo shape in
                 shapes.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            try
            {
                shape.Invoke(obj: null, parameters: [Stream.CreateSink<int>(), Stream.CreateSink<int>()]);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is InvalidOperationException)
            {
                threw.Add(shape.Name);
            }
        }

        await Assert.That(threw).IsEquivalentTo(marked);
    }

    [Test]
    [Arguments("s.Listen(async x => await Save(x));", "SF2003 Listen")]
    [Arguments("s.ListenOnce(async x => await Save(x));", "SF2003 ListenOnce")]
    [Arguments("s.Hold(0).Listen(async x => { await Save(x); });", "SF2003 Listen")]
    [Arguments("s.ListenOn(static action => action(), async x => await Save(x));", "SF2003 ListenOn")]
    [Arguments("s.Listen(SaveNow);", "SF2003 Listen")]
    [Arguments("Transaction.Run(async () => { s.Send(1); await Save(1); s.Send(2); });", "SF2004 Run")]
    [Arguments("Transaction.RunVoid(async () => { s.Send(1); await Save(1); });", "SF2004 RunVoid")]
    [Arguments("Transaction.Post(async () => await Save(1));", "SF2004 Post")]
    [Arguments("Transaction.OnStart(async () => await Save(1));", "SF2004 OnStart")]
    [Arguments("Transaction.Run(SaveLater);", "SF2004 Run")]
    // These two bind the overload of Run for an action, thus the function is async void.
    [Arguments("Transaction.Run(SaveOne);", "SF2004 Run")]
    [Arguments("Transaction.Run(async () => throw new InvalidOperationException());", "SF2004 Run")]
    // A function that gives back a task and is not async runs all its code in the transaction.
    [Arguments("Transaction.Run(() => s.ListenOnceAsync());", "")]
    [Arguments("Transaction.Run(() => { s.Send(1); s.Send(2); });", "")]
    [Arguments("s.Listen(x => Save(x));", "")]
    [Arguments("s.Map(async x => { await Save(x); return x; });", "")]
    [Arguments("s.Listen(x => { Func<Task> save = async () => await Save(x); });", "")]
    public async Task AnAsyncFunctionGetsAWarning(string statement, string expected)
    {
        IReadOnlyList<Diagnostic> reports =
            await Reports(
                $$"""
                  using System;
                  using System.Threading.Tasks;
                  using SodaFlow;

                  public static class Sample
                  {
                      public static void Start(StreamSink<int> s) { {{statement}} }

                      private static Task Save(int x) => Task.CompletedTask;

                      private static async void SaveNow(int x) => await Save(x);

                      private static async void SaveOne() => await Save(1);

                      private static async Task SaveLater() => await Save(1);
                  }
                  """);

        await Assert.That(
                string.Join(
                    separator: ',',
                    values: reports.Select(static report => $"{report.Id} {NameIn(report.GetMessage())}")))
            .IsEqualTo(expected);

        await Assert.That(reports.All(static report => report.Severity == DiagnosticSeverity.Warning)).IsTrue();
    }

    // The name between the quotation marks of a message.
    private static string NameIn(string message) => message.Split('\'')[1];

    private static bool IsMarked(string line) =>
        line.TrimEnd().EndsWith(value: Mark, comparisonType: StringComparison.Ordinal);

    private static Task<string> ReadShapes() =>
        File.ReadAllTextAsync(Path.Combine(path1: AppContext.BaseDirectory, path2: "CallbackShapes.cs"));

    private static CSharpCompilation Compile(string source) =>
        AnalyzerHarness.Compile(source: source, libraries: Libraries, assemblyName: "Callbacks");

    private static Task<IReadOnlyList<Diagnostic>> Reports(string source) =>
        AnalyzerHarness.Analyze(analyzer: new CallbackAnalyzer(), compilation: Compile(source));
}
