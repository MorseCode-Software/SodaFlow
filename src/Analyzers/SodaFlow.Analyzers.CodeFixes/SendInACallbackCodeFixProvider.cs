using System.Collections.Immutable;
using System.Composition;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Simplification;

namespace SodaFlow.Analyzers.CodeFixes;

/// <summary>
///     The fix for SF2002, a <c>Send</c> in a function that runs inside a
///     transaction. It puts the call in <c>Transaction.Post</c>, which runs the
///     call after the transaction.
/// </summary>
/// <remarks>
///     The provider offers the fix for a call, and not for a method group such as
///     <c>s.Listen(other.Send)</c>.
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(SendInACallbackCodeFixProvider))]
[Shared]
// ReSharper disable once InheritdocConsiderUsage - This class has its own summary, which says more than the base class does.
public sealed class SendInACallbackCodeFixProvider : CodeFixProvider
{
    /// <summary>The id of the rule that this provider fixes.</summary>
    public const string DiagnosticId = "SF2002";

    /// <summary>The key of the fix.</summary>
    public const string PostKey = "SF2002.Post";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(DiagnosticId);

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        if (await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false) is not { } root)
        {
            return;
        }

        foreach (Diagnostic diagnostic in context.Diagnostics)
        {
            if (root.FindNode(span: diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
                is InvocationExpressionSyntax send)
            {
                context.RegisterCodeFix(
                    action: CodeAction.Create(
                        title: "Send after the transaction with 'Transaction.Post'",
                        createChangedDocument: token =>
                            Post(document: context.Document, send: Whole(send), cancellation: token),
                        equivalenceKey: PostKey),
                    diagnostic: diagnostic);
            }
        }
    }

    // The call with the conditional access that holds it, as in maybe?.Send(1).
    private static ExpressionSyntax Whole(ExpressionSyntax send)
    {
        ExpressionSyntax whole = send;

        while (whole.Parent is ConditionalAccessExpressionSyntax access && access.WhenNotNull == whole)
        {
            whole = access;
        }

        return whole;
    }

    private static async Task<Document> Post(Document document, ExpressionSyntax send, CancellationToken cancellation)
    {
        SyntaxNode root =
            await document.GetSyntaxRootAsync(cancellation).ConfigureAwait(false)
            ?? await send.SyntaxTree.GetRootAsync(cancellation).ConfigureAwait(false);

        // The full name is correct where a different Transaction is in scope, such as that of System.Transactions. The
        // simplifier makes it short where it can.
        ExpressionSyntax name =
            SyntaxFactory.ParseExpression("global::SodaFlow.Transaction.Post")
                .WithAdditionalAnnotations(Simplifier.Annotation);

        InvocationExpressionSyntax post =
            SyntaxFactory.InvocationExpression(
                    expression: name,
                    argumentList: SyntaxFactory.ArgumentList(
                        SyntaxFactory.SingletonSeparatedList(
                            SyntaxFactory.Argument(SyntaxFactory.ParenthesizedLambdaExpression(send.WithoutTrivia())))))
                .WithTriviaFrom(send)
                .WithAdditionalAnnotations(Formatter.Annotation);

        return document.WithSyntaxRoot(root.ReplaceNode(oldNode: send, newNode: post));
    }
}
