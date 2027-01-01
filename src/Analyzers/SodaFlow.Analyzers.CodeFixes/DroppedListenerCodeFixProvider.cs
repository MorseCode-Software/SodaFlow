using System.Collections.Generic;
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
using Microsoft.CodeAnalysis.Editing;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Simplification;

namespace SodaFlow.Analyzers.CodeFixes;

/// <summary>
///     The fixes for SF2001, a listener or the status of a pipeline that nothing
///     holds. Each fix gives the result a holder, and the user chooses the one
///     whose lifetime is right.
/// </summary>
/// <remarks>
///     <para>
///         The field fix puts the result in a new private field, so that it lives
///         as long as its owner. The provider offers it in an instance member of a
///         class, where the code can write a field of the instance. In a static
///         member, a static field holds the result for the life of the process.
///         Thus, the provider does not offer the fix there.
///     </para>
///     <para>
///         The provider also does not offer the field fix in the body of a loop,
///         or between a label and a subsequent <c>goto</c> to that label. It does
///         not offer it in a lambda, an anonymous method, or a local
///         function. That code can run more than once, and each run writes the
///         same field. The field keeps only the last result, thus the fix drops
///         the others.
///     </para>
///     <para>
///         The provider does not offer the field fix when the type of the result
///         names a type parameter of a method. Only the method can use that type
///         parameter, thus a field of that type does not compile.
///     </para>
///     <para>
///         The <c>using</c> fix makes a <c>using</c> declaration of the result,
///         so that it lives to the end of its block and then stops. The provider
///         offers it for a statement in a block and for a top-level statement,
///         where C# allows that declaration.
///         C# does not allow it where a <c>goto</c> jumps over the declaration.
///         The provider does not offer it for the last code of a block, because it
///         stops the result at once there.
///     </para>
///     <para>
///         There is no fix for all the reports at one time. Each fix gives a name,
///         and two fixes in one scope that are made apart can give the same name.
///     </para>
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(DroppedListenerCodeFixProvider))]
[Shared]
// ReSharper disable once InheritdocConsiderUsage - This class has its own summary, which says more than the base class does.
public sealed class DroppedListenerCodeFixProvider : CodeFixProvider
{
    /// <summary>The id of the rule that this provider fixes.</summary>
    public const string DiagnosticId = "SF2001";

    /// <summary>The key of the field fix.</summary>
    public const string FieldKey = "SF2001.Field";

    /// <summary>The key of the <c>using</c> fix.</summary>
    public const string UsingKey = "SF2001.Using";

    // The analyzer sets these in each report. They are copies of ListenerAnalyzer.HeldKey and
    // ListenerAnalyzer.Listener, because this assembly does not reference the analyzer.
    private const string HeldKey = "Held";

    private const string Listener = "listener";

    // A copy of ListenerAnalyzer.Group. The report is on the creation of a group, and no fix here is for it.
    private const string Group = "group";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(DiagnosticId);

    /// <inheritdoc />
    public override FixAllProvider? GetFixAllProvider() => null;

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
            if ((diagnostic.Properties.TryGetValue(key: HeldKey, value: out string? held) && held == Group)
                || root.FindNode(span: diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
                    .FirstAncestorOrSelf<InvocationExpressionSyntax>() is not { } call
                || DroppedListener.Find(
                    call: call,
                    model: model,
                    held: held ?? Listener,
                    cancellation: cancellation) is not { } dropped)
            {
                continue;
            }

            if (FieldOwner(dropped) is { } owner
                && CanWriteAField(dropped)
                && RunsOnce(dropped)
                && !NamesATypeParameterOfAMethod(FieldType(dropped)))
            {
                context.RegisterCodeFix(
                    action: CodeAction.Create(
                        title: $"Keep the {dropped.Held} in a field",
                        createChangedDocument: token => KeepInAField(document: document, dropped: dropped, owner: owner, cancellation: token),
                        equivalenceKey: FieldKey),
                    diagnostic: diagnostic);
            }

            if (CanHoldWithUsing(dropped))
            {
                context.RegisterCodeFix(
                    action: CodeAction.Create(
                        title: $"Hold the {dropped.Held} to the end of the block with 'using'",
                        createChangedDocument: token => HoldWithUsing(document: document, dropped: dropped, cancellation: token),
                        equivalenceKey: UsingKey),
                    diagnostic: diagnostic);
            }
        }
    }

    // The class that gets the field: the type that has the call. The call must be in an instance
    // member of the type, with no static function between them. A struct does not qualify, because
    // a lambda in a struct cannot write a field of the instance.
    private static TypeDeclarationSyntax? FieldOwner(DroppedListener dropped)
    {
        foreach (SyntaxNode node in dropped.Call.Ancestors())
        {
            switch (node)
            {
                case AnonymousFunctionExpressionSyntax function when function.Modifiers.Any(SyntaxKind.StaticKeyword):
                case LocalFunctionStatementSyntax local when local.Modifiers.Any(SyntaxKind.StaticKeyword):
                    return null;
                case TypeDeclarationSyntax type:
                    return type is ClassDeclarationSyntax
                           || (type is RecordDeclarationSyntax record && !record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword))
                        ? type
                        : null;
            }
        }

        return null;
    }

    // True when the member that has the call is a method of the instance. A static member and the
    // initializer of a field cannot use this. A declaration keeps its local when other code uses
    // the local, or when it has more than one local.
    private static bool CanWriteAField(DroppedListener dropped)
    {
        ISymbol? member = dropped.Model.GetEnclosingSymbol(dropped.Call.SpanStart);

        while (member is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
        {
            member = member.ContainingSymbol;
        }

        if (member is not IMethodSymbol { IsStatic: false })
        {
            return false;
        }

        return dropped.Form != DroppedForm.Declaration
               || (dropped.Statement is LocalDeclarationStatementSyntax { Declaration.Variables.Count: 1 }
                   && ReferencesOf(dropped: dropped, local: dropped.Local).Count == 0);
    }

    // True when the call runs at most once in each run of its member. A call in the body of a loop,
    // in a function in the member, or in a loop of a goto, can run more than once. Each run then writes the same field,
    // and the field holds only the last result. Thus, nothing keeps the earlier results, and the
    // warning stops.
    private static bool RunsOnce(DroppedListener dropped)
    {
        SyntaxNode inner = dropped.Call;

        foreach (SyntaxNode node in dropped.Call.Ancestors())
        {
            if (node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax || LoopBodyOf(node) == inner)
            {
                return false;
            }

            if (node is MemberDeclarationSyntax)
            {
                break;
            }

            inner = node;
        }

        int position = dropped.Call.SpanStart;

        return !JumpsNear(dropped).Any(jump => jump.Label.SpanStart < position && jump.Goto.SpanStart > position);
    }

    // The goto statements in the member of the call, each with the label that it goes to. The label of a goto case is
    // the label of the switch.
    private static IEnumerable<(GotoStatementSyntax Goto, SyntaxNode Label)> JumpsNear(DroppedListener dropped)
    {
        foreach (GotoStatementSyntax jump in MemberOf(dropped).DescendantNodes().OfType<GotoStatementSyntax>())
        {
            if (dropped.Model.GetOperation(jump) is IBranchOperation { Target.DeclaringSyntaxReferences: var labels }
                && labels.FirstOrDefault() is { } label)
            {
                yield return (jump, label.GetSyntax());
            }
        }
    }

    // True when a goto and its label are on the two sides of the statement, and the label is in the block of the
    // statement. C# does not allow such a jump over a using declaration.
    private static bool HasAJumpOver(DroppedListener dropped, SyntaxNode statement) =>
        JumpsNear(dropped)
            .Any(jump =>
                jump.Label.AncestorsAndSelf().First(static node => node.Parent is not LabeledStatementSyntax) is StatementSyntax label
                && BlockOf(label) is { } block
                && block == BlockOf(statement)
                && jump.Label.SpanStart < statement.SpanStart != jump.Goto.SpanStart < statement.SpanStart);

    // The statement that a loop runs at each turn. Null for a node that is not a loop.
    private static StatementSyntax? LoopBodyOf(SyntaxNode node) =>
        node switch
        {
            ForStatementSyntax loop => loop.Statement,
            CommonForEachStatementSyntax loop => loop.Statement,
            WhileStatementSyntax loop => loop.Statement,
            DoStatementSyntax loop => loop.Statement,
            _ => null
        };

    // True when C# allows a using declaration in the place of the statement: a statement of a block or a top-level
    // statement, in C# 8 or later. Each listener and each status is an IDisposable, but a declaration can give its local
    // another type. The code cannot assign a using local, thus a declaration whose local the code uses again keeps its
    // form. A goto cannot jump over the declaration. When no code runs after the declaration in its block, the
    // declaration stops the listener at once. The rule does not report a using or a const declaration.
    private static bool CanHoldWithUsing(DroppedListener dropped)
    {
        if (dropped.Statement is not { } statement
            || BlockOf(statement) is not { } block
            || statement.SyntaxTree.Options is not CSharpParseOptions { LanguageVersion: >= LanguageVersion.CSharp8 }
            || dropped.Model.Compilation.GetSpecialType(SpecialType.System_IDisposable) is not { } disposable
            || !StatementsOf(block).Any(next => next.SpanStart > statement.SpanStart && RunsCode(next))
            || HasAJumpOver(dropped: dropped, statement: statement))
        {
            return false;
        }

        return dropped.Form switch
        {
            DroppedForm.Statement or DroppedForm.Discard => true,
            DroppedForm.Declaration =>
                statement is LocalDeclarationStatementSyntax { Declaration.Variables.Count: 1 }
                && dropped.Local is { Type: var type }
                && ReferencesOf(dropped: dropped, local: dropped.Local).Count == 0
                && dropped.Model.Compilation.ClassifyCommonConversion(source: type, destination: disposable).IsImplicit,
            _ => false
        };
    }

    // False for a statement that runs no code before the end of its block.
    private static bool RunsCode(StatementSyntax statement) =>
        statement is not (EmptyStatementSyntax
            or LocalFunctionStatementSyntax
            or BreakStatementSyntax
            or ContinueStatementSyntax
            or ReturnStatementSyntax { Expression: null });

    private static async Task<Document> KeepInAField(
        Document document,
        DroppedListener dropped,
        TypeDeclarationSyntax owner,
        CancellationToken cancellation)
    {
        DocumentEditor editor = await DocumentEditor.CreateAsync(document: document, cancellationToken: cancellation).ConfigureAwait(false);
        SemanticModel model = dropped.Model;
        ISet<string> taken = dropped.NamesNear(owner);

        // The fix removes a local that it takes the place of. The field can have its name, unless the name means something
        // in the body of the class, where the local is not in scope: a member of the class or of a base, or a type.
        if (dropped.Local is { } replaced
            && (dropped.Form == DroppedForm.Declaration || UnusedDeclaration(dropped) != null)
            && model.LookupSymbols(position: owner.OpenBraceToken.Span.End, name: replaced.Name).IsEmpty)
        {
            taken.Remove(replaced.Name);
        }

        SyntaxToken name = dropped.NameFor(taken);
        ITypeSymbol fieldType = FieldType(dropped);

        TypeSyntax typeSyntax = SyntaxFactory.ParseTypeName(fieldType.ToMinimalDisplayString(semanticModel: model, position: owner.SpanStart));

        if (model.GetNullableContext(owner.OpenBraceToken.SpanStart).AnnotationsEnabled() && fieldType.IsReferenceType)
        {
            typeSyntax = SyntaxFactory.NullableType(typeSyntax.WithoutTrivia());
        }

        FieldDeclarationSyntax field =
            SyntaxFactory.FieldDeclaration(
                    SyntaxFactory.VariableDeclaration(
                        type: typeSyntax,
                        variables: SyntaxFactory.SingletonSeparatedList(SyntaxFactory.VariableDeclarator(name))))
                .WithModifiers(SyntaxFactory.TokenList(SyntaxFactory.Token(SyntaxKind.PrivateKeyword)))
                .WithAdditionalAnnotations(Formatter.Annotation);

        ExpressionSyntax access =
            SyntaxFactory.MemberAccessExpression(
                    kind: SyntaxKind.SimpleMemberAccessExpression,
                    expression: SyntaxFactory.ThisExpression(),
                    name: SyntaxFactory.IdentifierName(name))
                .WithAdditionalAnnotations(Simplifier.Annotation);

        if (dropped.Form is DroppedForm.Statement or DroppedForm.ExpressionBody)
        {
            editor.ReplaceNode(
                node: dropped.Result,
                newNode: SyntaxFactory.AssignmentExpression(
                        kind: SyntaxKind.SimpleAssignmentExpression,
                        left: access,
                        right: dropped.Result.WithoutTrivia())
                    .WithTriviaFrom(dropped.Result)
                    .WithAdditionalAnnotations(Formatter.Annotation));
        }
        else if (dropped.Result.Parent is AssignmentExpressionSyntax assignment)
        {
            // A discard, or an assignment to a local.
            editor.ReplaceNode(node: assignment.Left, newNode: access.WithTriviaFrom(assignment.Left));
            RemoveUnusedDeclaration(editor: editor, dropped: dropped);
        }
        else if (dropped.Statement is LocalDeclarationStatementSyntax declaration)
        {
            editor.ReplaceNode(
                node: declaration,
                newNode: SyntaxFactory.ExpressionStatement(
                        SyntaxFactory.AssignmentExpression(
                            kind: SyntaxKind.SimpleAssignmentExpression,
                            left: access,
                            right: dropped.Result.WithoutTrivia()))
                    .WithTriviaFrom(declaration)
                    .WithAdditionalAnnotations(Formatter.Annotation));
        }

        if (owner.Members.OfType<FieldDeclarationSyntax>().LastOrDefault() is { } last)
        {
            editor.InsertAfter(node: last, newNode: field);
        }
        else
        {
            editor.InsertMembers(declaration: owner, index: 0, members: [field]);
        }

        return editor.GetChangedDocument();
    }

    // The type of the field: the type of a local that the code declares with a type, or else the
    // type of the result.
    private static ITypeSymbol FieldType(DroppedListener dropped) =>
        dropped is { Form: DroppedForm.Declaration, Statement: LocalDeclarationStatementSyntax { Declaration.Type.IsVar: false }, Local: { } local }
            ? local.Type
            : dropped.ListenerType;

    // True when the type names a type parameter of a method, at any depth. Only the method can use
    // that type parameter, thus a field of that type does not compile.
    private static bool NamesATypeParameterOfAMethod(ITypeSymbol type) =>
        type switch
        {
            ITypeParameterSymbol parameter => parameter.TypeParameterKind == TypeParameterKind.Method,
            IArrayTypeSymbol array => NamesATypeParameterOfAMethod(array.ElementType),
            IPointerTypeSymbol pointer => NamesATypeParameterOfAMethod(pointer.PointedAtType),
            INamedTypeSymbol named =>
                named.TypeArguments.Any(NamesATypeParameterOfAMethod)
                || (named.ContainingType is { } containing && NamesATypeParameterOfAMethod(containing)),
            _ => false
        };

    // An assignment to a local leaves the declaration of the local with no use, which is a warning.
    // The fix removes the declarator of that local when it has no value and nothing else uses the
    // local. When the local is the only one of its statement, the fix removes the statement.
    private static void RemoveUnusedDeclaration(SyntaxEditor editor, DroppedListener dropped)
    {
        if (UnusedDeclaration(dropped) is { } declarator)
        {
            editor.RemoveNode(
                node: declarator.Parent is VariableDeclarationSyntax { Variables.Count: 1, Parent: LocalDeclarationStatementSyntax statement }
                    ? statement
                    : declarator,
                options: SyntaxRemoveOptions.KeepNoTrivia);
        }
    }

    private static VariableDeclaratorSyntax? UnusedDeclaration(DroppedListener dropped) =>
        dropped is { Form: DroppedForm.LocalAssignment, Local: { } local }
        && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax
        {
            Initializer: null,
            Parent: VariableDeclarationSyntax { Parent: LocalDeclarationStatementSyntax }
        } declarator
        && ReferencesOf(dropped: dropped, local: local).Count == 1
            ? declarator
            : null;

    private static async Task<Document> HoldWithUsing(Document document, DroppedListener dropped, CancellationToken cancellation)
    {
        SyntaxNode root =
            await document.GetSyntaxRootAsync(cancellation).ConfigureAwait(false)
            ?? await dropped.Call.SyntaxTree.GetRootAsync(cancellation).ConfigureAwait(false);

        if (dropped.Statement is not { } statement)
        {
            return document;
        }

        StatementSyntax replacement;

        if (statement is LocalDeclarationStatementSyntax declaration)
        {
            replacement =
                declaration.WithoutLeadingTrivia()
                    .WithUsingKeyword(
                        SyntaxFactory.Token(
                            leading: declaration.GetLeadingTrivia(),
                            kind: SyntaxKind.UsingKeyword,
                            trailing: SyntaxFactory.TriviaList(SyntaxFactory.Space)));
        }
        else
        {
            SyntaxToken name = dropped.NameFor(dropped.NamesNear(MemberOf(dropped)));

            replacement =
                SyntaxFactory.LocalDeclarationStatement(
                        SyntaxFactory.VariableDeclaration(
                            type: SyntaxFactory.IdentifierName("var"),
                            variables: SyntaxFactory.SingletonSeparatedList(
                                SyntaxFactory.VariableDeclarator(name)
                                    .WithInitializer(SyntaxFactory.EqualsValueClause(dropped.Result.WithoutTrivia())))))
                    .WithUsingKeyword(SyntaxFactory.Token(SyntaxKind.UsingKeyword))
                    .WithTriviaFrom(statement)
                    .WithAdditionalAnnotations(Formatter.Annotation);
        }

        return document.WithSyntaxRoot(root.ReplaceNode(oldNode: statement, newNode: replacement));
    }

    // The member that has the call. Each top-level statement is a member of its own in the syntax, and all of them are
    // one method. Thus, the member of such a statement is the file.
    private static SyntaxNode MemberOf(DroppedListener dropped) =>
        dropped.Call.FirstAncestorOrSelf<MemberDeclarationSyntax>() is { } member and not GlobalStatementSyntax
            ? member
            : dropped.Call.SyntaxTree.GetRoot();

    // The block of the statement, or the file for a top-level statement. Null for a statement in a different place,
    // such as the body of an if with no block.
    private static SyntaxNode? BlockOf(SyntaxNode statement) =>
        statement.Parent is GlobalStatementSyntax ? statement.Parent.Parent : statement.Parent as BlockSyntax;

    private static IEnumerable<StatementSyntax> StatementsOf(SyntaxNode block) =>
        block is BlockSyntax { Statements: var statements }
            ? statements
            : block.ChildNodes().OfType<GlobalStatementSyntax>().Select(static global => global.Statement);

    // The identifiers in the member of the call that name the local, but for its declaration.
    private static List<IdentifierNameSyntax> ReferencesOf(DroppedListener dropped, ISymbol? local)
    {
        if (local == null)
        {
            return [];
        }

        return
        [
            .. MemberOf(dropped).DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(name => name.Identifier.ValueText == local.Name
                               && SymbolEqualityComparer.Default.Equals(x: dropped.Model.GetSymbolInfo(name).Symbol, y: local))
        ];
    }
}
