using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace SodaFlow.Analyzers.CodeFixes;

/// <summary>
///     The parameters of SodaFlow that a release renamed. A parameter cannot keep
///     an obsolete form, because two overloads cannot differ only in the names of
///     their parameters. Thus, a caller that names the argument gets an error, and
///     this table gives the new name.
/// </summary>
/// <remarks>
///     <para>
///         A row names the type that declares the method, the method, the old
///         name, and the new name. The fix uses a row only for a method that has a
///         parameter with the new name.
///     </para>
///     <para>
///         The parameters of 6.0 follow one rule, and have no rows: in a method of
///         SodaFlow, the letter of a stream, a cell, or a behavior became the word,
///         and its number stayed. Thus, <c>s2</c> is <c>stream2</c>, <c>c</c> is
///         <c>cell</c>, and <c>b8</c> is <c>behavior8</c>. The <c>a</c> of a send
///         is <c>value</c>.
///     </para>
/// </remarks>
public static class ArgumentRenames
{
    private const string Streams = "SodaFlow.StreamExtensionMethods";
    private const string Cells = "SodaFlow.CellExtensionMethods";
    private const string AsyncStreams = "SodaFlow.Async.AsyncStreamExtensions";
    private const string Factory = "SodaFlow.Bindable.ObjectModel.BindableFactory";
    private const string FactoryInterface = "SodaFlow.Bindable.ObjectModel.IBindableFactory";
    private const string Collection = "SodaFlow.Collections.ReactiveCollection";
    private const string AsyncListenStatusExtensions = "SodaFlow.Async.AsyncListenStatusExtensions";
    private const string AsyncMapStatusExtensions = "SodaFlow.Async.AsyncMapStatusExtensions";

    private static readonly Regex OneLetter = new(pattern: "^([scb])([1-8]?)$", options: RegexOptions.CultureInvariant);

    /// <summary>Gets each rename, in the order of the table.</summary>
    public static IReadOnlyList<ArgumentRename> All { get; } = Rows();

    private static readonly Dictionary<(string Type, string Method, string Parameter), string> NewNames =
        All.ToDictionary(
            keySelector: static row => (row.Type, row.Method, row.OldName),
            elementSelector: static row => row.NewName);

    /// <summary>
    ///     Gives the new name of an argument of a method, from a row or from the
    ///     rule of 6.0, or null.
    /// </summary>
    /// <param name="method">A method that the call can bind to.</param>
    /// <param name="oldName">The name of the argument in the call.</param>
    /// <returns>The new name, or null.</returns>
    internal static string? NewName(IMethodSymbol method, string oldName)
    {
        IMethodSymbol declared = (method.ReducedFrom ?? method).OriginalDefinition;

        if (declared.ContainingType is not { } type || !InSodaFlow(type))
        {
            return null;
        }

        if (NewNames.TryGetValue(
                key: (MemberRenames.MetadataName(type), declared.Name, oldName),
                value: out string? newName))
        {
            return newName;
        }

        if (oldName == "a" && declared.Name == "Send")
        {
            return "value";
        }

        Match match = OneLetter.Match(oldName);

        return match.Success
            ? match.Groups[1].Value switch
              {
                  "s" => "stream",
                  "c" => "cell",
                  _ => "behavior"
              }
              + match.Groups[2].Value
            : null;
    }

    private static bool InSodaFlow(ISymbol type)
    {
        INamespaceSymbol? ns = type.ContainingNamespace;

        while (ns is { ContainingNamespace.IsGlobalNamespace: false })
        {
            ns = ns.ContainingNamespace;
        }

        return ns?.Name == "SodaFlow";
    }

    // 7.0.0 (G73): the name of a stream, a cell, or a sink says its type.
    private static ArgumentRename[] Rows() =>
    [
        .. MergeRows(),
        Row(type: Cells, method: "OrElseStreams", oldName: "items", newName: "itemsCell"),
        Row(type: Cells, method: "MergeStreams", oldName: "items", newName: "itemsCell"),
        Row(type: "SodaFlow.Time.ITimerSystem`1", method: "At", oldName: "deadline", newName: "deadlineCell"),
        Row(type: "SodaFlow.Time.TimerSystem`1", method: "At", oldName: "deadline", newName: "deadlineCell"),
        .. AsyncRows("MapAsync"),
        .. AsyncRows("ListenAsync"),
        Row(type: AsyncStreams, method: "MapAsync", oldName: "results", newName: "resultsStreamSink"),
        Row(type: AsyncStreams, method: "MapAsync", oldName: "errors", newName: "errorsStreamSink"),
        Row(type: "SodaFlow.Async.AsyncListenStatus`1", method: "Execute", oldName: "value", newName: "valueCell"),
        Row(type: "SodaFlow.Async.AsyncMapStatus`2", method: "Execute", oldName: "value", newName: "valueCell"),
        Row(type: AsyncListenStatusExtensions, method: "Execute", oldName: "value", newName: "valueCell"),
        Row(type: AsyncMapStatusExtensions, method: "Execute", oldName: "value", newName: "valueCell"),
        Row(type: Collection, method: "Create", oldName: "initialItems", newName: "initialItemsCell"),
        Row(type: Factory, method: "CreateTwoWay", oldName: "sink", newName: "cellSink"),
        Row(type: FactoryInterface, method: "CreateTwoWay", oldName: "sink", newName: "cellSink")
    ];

    // Merge of 3 to 8 streams: s3 to s8 are stream3 to stream8.
    private static IEnumerable<ArgumentRename> MergeRows()
    {
        for (int n = 3; n <= 8; n++)
        {
            yield return Row(type: Streams, method: "Merge", oldName: $"s{n}", newName: $"stream{n}");
        }
    }

    // The inputs of MapAsync and ListenAsync are streams.
    private static IEnumerable<ArgumentRename> AsyncRows(string method) =>
    [
        Row(type: AsyncStreams, method: method, oldName: "source", newName: "sourceStream"),
        Row(type: AsyncStreams, method: method, oldName: "cancelAll", newName: "cancelAllStream"),
        Row(type: AsyncStreams, method: method, oldName: "cancelMatching", newName: "cancelMatchingStream")
    ];

    private static ArgumentRename Row(string type, string method, string oldName, string newName) =>
        new(type: type, method: method, oldName: oldName, newName: newName);
}

/// <summary>One rename of a parameter of SodaFlow.</summary>
/// <param name="type">The metadata name of the type that declares the method.</param>
/// <param name="method">The name of the method.</param>
/// <param name="oldName">The old name of the parameter.</param>
/// <param name="newName">The new name of the parameter.</param>
public sealed class ArgumentRename(string type, string method, string oldName, string newName)
{
    /// <summary>Gets the metadata name of the type that declares the method.</summary>
    public string Type { get; } = type;

    /// <summary>Gets the name of the method.</summary>
    public string Method { get; } = method;

    /// <summary>Gets the old name of the parameter.</summary>
    public string OldName { get; } = oldName;

    /// <summary>Gets the new name of the parameter.</summary>
    public string NewName { get; } = newName;
}
