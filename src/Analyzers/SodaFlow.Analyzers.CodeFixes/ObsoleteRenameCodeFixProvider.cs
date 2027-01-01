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
///     renamed. It puts in the new name, from <see cref="MemberRenames" />.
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
    /// <summary>The id of the warning of the compiler that this provider fixes.</summary>
    public const string DiagnosticId = "CS0618";

    /// <summary>The key of the fix. Each rename has the same key, thus one fix of all renames each one.</summary>
    public const string Key = "SodaFlow.RenameObsolete";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(DiagnosticId);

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
                || Member(model: model, name: name, cancellation: cancellation) is not { } member
                || MemberRenames.NewName(member) is not { } newName
                || member.ContainingType.GetMembers(newName).IsEmpty)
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

    // The member that the name binds to. An overload that the compiler cannot choose still has a
    // candidate, and the candidates of one name have one type.
    private static ISymbol? Member(SemanticModel model, ExpressionSyntax name, CancellationToken cancellation)
    {
        SymbolInfo info = model.GetSymbolInfo(expression: name, cancellationToken: cancellation);

        return info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
    }

    private static Document Rename(Document document, SyntaxNode root, SimpleNameSyntax name, string newName)
    {
        SyntaxToken old = name.Identifier;

        SyntaxToken renamed =
            SyntaxFactory.Identifier(leading: old.LeadingTrivia, text: newName, trailing: old.TrailingTrivia);

        return document.WithSyntaxRoot(root.ReplaceToken(oldToken: old, newToken: renamed));
    }
}
