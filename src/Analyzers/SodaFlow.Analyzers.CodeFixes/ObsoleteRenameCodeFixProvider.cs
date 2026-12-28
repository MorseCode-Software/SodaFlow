using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SodaFlow.Analyzers.CodeFixes;

/// <summary>
///     The fix for the compiler's CS0618 on a member of SodaFlow that a release
///     renamed, and for CS1061 where the next major release removed the old name.
///     It puts in the new name, from <see cref="MemberRenames" />.
/// </summary>
/// <remarks>
///     <para>
///         The provider offers the fix only for a member that has a row in the
///         table, and only when the type of that member also has a member with
///         the new name. Thus, a row for a release that the project does not use
///         yet offers nothing. An obsolete member of other code gets no fix.
///     </para>
///     <para>
///         A fix of all the reports at one time renames each call. Each fix
///         changes one name only, thus two fixes never overlap.
///     </para>
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ObsoleteRenameCodeFixProvider))]
[Shared]
// ReSharper disable once InheritdocConsiderUsage - This class has its own summary, which says more than the base class does.
public sealed class ObsoleteRenameCodeFixProvider : CodeFixProvider
{
    /// <summary>The id of the warning of the compiler for an obsolete member.</summary>
    public const string DiagnosticId = "CS0618";

    /// <summary>The id of the error of the compiler for a member that the type does not have.</summary>
    public const string NoSuchMemberId = "CS1061";

    /// <summary>The key of the fix. Each rename has the same key, thus one fix of all renames each one.</summary>
    public const string Key = "SodaFlow.RenameObsolete";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } =
        ImmutableArray.Create(item1: DiagnosticId, item2: NoSuchMemberId);

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        Document document = context.Document;
        CancellationToken cancellation = context.CancellationToken;

        if (await document.GetSyntaxRootAsync(cancellation).ConfigureAwait(false) is not { } root
            || await document.GetSemanticModelAsync(cancellation).ConfigureAwait(false) is not { } model)
        {
            return;
        }

        foreach (Diagnostic diagnostic in context.Diagnostics)
        {
            if (NameAt(root.FindNode(span: diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)) is not
                {
                } name
                || (diagnostic.Id == NoSuchMemberId
                    ? NewNameOfRemoved(model: model, name: name, cancellation: cancellation)
                    : NewNameOfObsolete(model: model, name: name, cancellation: cancellation)) is not { } newName)
            {
                continue;
            }

            context.RegisterCodeFix(
                action: CodeAction.Create(
                    title: $"Use {newName}",
                    createChangedDocument: _ =>
                        Task.FromResult(Rename(document: document, root: root, name: name, newName: newName)),
                    equivalenceKey: Key),
                diagnostic: diagnostic);
        }
    }

    // The name of the member in the node of the report: the name itself, or the name after the dot of
    // a member access, or of a conditional access.
    private static SimpleNameSyntax? NameAt(SyntaxNode node) =>
        node switch
        {
            SimpleNameSyntax simple => simple,
            MemberAccessExpressionSyntax access => access.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } => access.Name,
            _ => null
        };

    // The new name of the obsolete member that the name binds to. An overload that the compiler
    // cannot choose still has a candidate, and the candidates of one name have one type.
    private static string? NewNameOfObsolete(SemanticModel model, ExpressionSyntax name, CancellationToken cancellation)
    {
        SymbolInfo info = model.GetSymbolInfo(expression: name, cancellationToken: cancellation);

        return (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is { } member
               && MemberRenames.NewName(member) is { } newName
               && !member.ContainingType.GetMembers(newName).IsEmpty
            ? newName
            : null;
    }

    // The new name of a member that the type before the dot no longer has. The name binds to
    // nothing, thus the type of the expression before the dot gives the row.
    private static string?
        NewNameOfRemoved(SemanticModel model, SimpleNameSyntax name, CancellationToken cancellation) =>
        name.Parent is MemberAccessExpressionSyntax access
        && access.Name == name
        && model.GetTypeInfo(expression: access.Expression, cancellationToken: cancellation).Type is { } type
            ? NewNameOnTheType(model: model, name: name, type: type)
              ?? NewNameOfAnExtension(model: model, name: name, type: type)
            : null;

    // The row of the type, of a base type, or of an interface. The type must have a member with the
    // new name.
    private static string? NewNameOnTheType(SemanticModel model, SimpleNameSyntax name, ITypeSymbol type) =>
        MemberRenames.NewNameOfRemoved(type: type, oldName: name.Identifier.ValueText) is { } newName
        && !model.LookupSymbols(position: name.SpanStart, container: type, name: newName).IsEmpty
            ? newName
            : null;

    // The row of an extension method names its static class, and not the type before the dot. Thus,
    // the new name must be an extension method that applies to that type, at that place.
    private static string? NewNameOfAnExtension(
        SemanticModel model,
        SimpleNameSyntax name,
        INamespaceOrTypeSymbol type) =>
        MemberRenames.RowsOf(name.Identifier.ValueText)
            .Where(row => model.Compilation.GetTypeByMetadataName(row.Type) is { IsStatic: true })
            .Select(static row => row.NewName)
            .FirstOrDefault(newName => model
                .LookupSymbols(
                    position: name.SpanStart,
                    container: type,
                    name: newName,
                    includeReducedExtensionMethods: true)
                .Any(static symbol => symbol is IMethodSymbol { ReducedFrom: not null }));

    private static Document Rename(Document document, SyntaxNode root, SimpleNameSyntax name, string newName)
    {
        SyntaxToken old = name.Identifier;

        SyntaxToken renamed =
            SyntaxFactory.Identifier(leading: old.LeadingTrivia, text: newName, trailing: old.TrailingTrivia);

        return document.WithSyntaxRoot(root.ReplaceToken(oldToken: old, newToken: renamed));
    }
}
