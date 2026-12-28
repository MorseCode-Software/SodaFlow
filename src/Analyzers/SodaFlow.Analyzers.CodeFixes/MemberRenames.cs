using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

namespace SodaFlow.Analyzers.CodeFixes;

/// <summary>
///     The members of SodaFlow that a release renamed. The old name stays beside
///     the new one, with the attribute <c>Obsolete</c>, until the next major
///     release, which removes it. The new member takes the same arguments and
///     gives a result of the same type. Where it behaves differently, the row has
///     a short note, which the title of the fix shows.
/// </summary>
/// <remarks>
///     A row names the type that declares the old member, not each type that
///     inherits it. The fix finds that type from the symbol of the member that a
///     call binds to. Thus, a call through a derived type or through an
///     interface needs the row of that type or interface.
/// </remarks>
public static class MemberRenames
{
    // IsRunning updates at each change of the queue, and IsRunningCell only when its value changes.
    private const string OnlyNewValues = "updates only when the value changes";

    private const string Maps = "SodaFlow.Async.AsyncMapStatus";

    private const string Folds = "SodaFlow.Collections.CollectionFoldExtensionMethods";

    private static readonly string[] EitherInterfaces = ["Two", "Three", "Four", "Five", "Six", "Seven", "Eight"];

    /// <summary>Gets each rename, in the order of the table.</summary>
    public static IReadOnlyList<MemberRename> All { get; } = Rows();

    private static readonly Dictionary<(string Type, string Member), MemberRename> RowsByMember =
        All.ToDictionary(keySelector: static row => (row.Type, row.OldName));

    /// <summary>
    ///     Gives the row of a member, or null when the table has no row for it.
    /// </summary>
    /// <param name="member">The member that a call binds to.</param>
    /// <returns>The row, or null.</returns>
    internal static MemberRename? RowOf(ISymbol member) =>
        member.ContainingType is { } type
        && RowsByMember.TryGetValue(
            key: (MetadataName(type.OriginalDefinition), member.Name),
            value: out MemberRename? row)
            ? row
            : null;

    /// <summary>
    ///     Gives the row of a member that the type, its base types, or its
    ///     interfaces no longer have, or null when the table has no row for it.
    /// </summary>
    /// <param name="type">The type of the expression before the dot.</param>
    /// <param name="oldName">The name after the dot.</param>
    /// <returns>The row, or null.</returns>
    internal static MemberRename? RowOfRemoved(ITypeSymbol type, string oldName)
    {
        IEnumerable<ITypeSymbol> types = [type, .. BaseTypes(type), .. type.AllInterfaces];

        foreach (ITypeSymbol candidate in types)
        {
            if (RowsByMember.TryGetValue(
                    key: (MetadataName(candidate.OriginalDefinition), oldName),
                    value: out MemberRename? row))
            {
                return row;
            }
        }

        return null;
    }

    /// <summary>Gives each row of the old name, in the order of the table.</summary>
    /// <param name="oldName">The name after the dot.</param>
    /// <returns>The rows.</returns>
    internal static IEnumerable<MemberRename> RowsOf(string oldName) => All.Where(row => row.OldName == oldName);

    private static IEnumerable<ITypeSymbol> BaseTypes(ITypeSymbol type)
    {
        for (ITypeSymbol? current = type.BaseType; current != null; current = current.BaseType)
        {
            yield return current;
        }
    }

    /// <summary>
    ///     Gives the name of a type as the table has it: the namespace, each
    ///     containing type with a plus sign, and the metadata name, which ends
    ///     with a grave accent and the count of the type parameters.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The name, such as <c>SodaFlow.Functional.Maybe`1</c>.</returns>
    internal static string MetadataName(ISymbol type)
    {
        StringBuilder name = new(type.MetadataName);

        for (INamedTypeSymbol? outer = type.ContainingType; outer != null; outer = outer.ContainingType)
        {
            name.Insert(index: 0, value: outer.MetadataName + "+");
        }

        if (type.ContainingNamespace is { IsGlobalNamespace: false } ns)
        {
            name.Insert(index: 0, value: ns.ToDisplayString() + ".");
        }

        return name.ToString();
    }

    private static MemberRename[] Rows() =>
    [
        .. TypesWithMatchAsyncVoid()
            .Select(static type => new MemberRename(type: type, oldName: "MatchAsyncVoid", newName: "MatchVoidAsync")),

        // 6.2.0 renames these, and 7.0.0 removes the old names (G73).
        new(type: Maps, oldName: "IsRunning", newName: "IsRunningCell", note: OnlyNewValues),
        new(
            type: "SodaFlow.Async.AsyncListenStatus",
            oldName: "IsRunning",
            newName: "IsRunningCell",
            note: OnlyNewValues),
        new(type: "SodaFlow.Async.AsyncMapStatus`1", oldName: "Items", newName: "ItemsCell"),
        new(type: "SodaFlow.Async.AsyncListenStatus`1", oldName: "Items", newName: "ItemsCell"),
        new(type: "SodaFlow.Collections.MappedItems`1", oldName: "Items", newName: "ItemsCell"),
        new(type: Folds, oldName: "Fold", newName: "UnorderedFold"),
        new(type: Folds, oldName: "FoldByIdentity", newName: "UnorderedFoldByIdentity"),

        // 7.0.0 renames these, with no obsolete form, because one is a member of an interface (G73).
        new(type: "SodaFlow.Time.ITimerSystem`1", oldName: "Time", newName: "TimeBehavior"),
        new(type: "SodaFlow.Time.TimerSystem`1", oldName: "Time", newName: "TimeBehavior")
    ];

    // SodaFlow.Functional 4.1.0 renamed MatchAsyncVoid, and 5.0.0 removes the old name.
    private static IEnumerable<string> TypesWithMatchAsyncVoid() =>
        Enumerable.Range(start: 2, count: 7)
            .Select(static arity => $"SodaFlow.Functional.Either`{arity}")
            .Concat(EitherInterfaces.Select(static count => $"SodaFlow.Functional.IEitherOf{count}"))
            .Concat(["SodaFlow.Functional.Maybe`1", "SodaFlow.Functional.IMaybe"]);
}

/// <summary>One rename of a member of SodaFlow.</summary>
/// <param name="type">The metadata name of the type that declares the old member.</param>
/// <param name="oldName">The obsolete name.</param>
/// <param name="newName">The name that replaces it.</param>
/// <param name="note">A short note where the new member behaves differently, or null.</param>
public sealed class MemberRename(string type, string oldName, string newName, string? note = null)
{
    /// <summary>Gets the metadata name of the type that declares the old member.</summary>
    public string Type { get; } = type;

    /// <summary>Gets the obsolete name.</summary>
    public string OldName { get; } = oldName;

    /// <summary>Gets the name that replaces it.</summary>
    public string NewName { get; } = newName;

    /// <summary>Gets the title of the fix, with the note where the row has one.</summary>
    internal string Title { get; } = note is null ? $"Use {newName}" : $"Use {newName} ({note})";
}
