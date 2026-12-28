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

namespace SodaFlow.Analyzers.CodeFixes;

/// <summary>
///     The fix for a call to SodaFlow that names an argument by a name that a
///     release changed. It puts in the new name, from <see cref="ArgumentRenames" />.
/// </summary>
/// <remarks>
///     <para>
///         The compiler gives CS1739 where no overload has the old name. Where
///         another overload still has it, the compiler binds to that one, and gives
///         CS1503, or CS0411 for a generic method. There, the fix renames the
///         argument only when its type fits the parameter with the new name.
///     </para>
///     <para>
///         The compiler reports one wrong argument for each call. Thus, one fix
///         renames each argument of the call that the table knows.
///     </para>
///     <para>
///         The compiler does not report a call in a lambda that is an argument of a
///         call with an error. Thus, the fix of all compiles the document again
///         after each round of renames, until no round finds one.
///     </para>
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(RenamedArgumentCodeFixProvider))]
[Shared]
// ReSharper disable once InheritdocConsiderUsage - This class has its own summary, which says more than the base class does.
public sealed class RenamedArgumentCodeFixProvider : CodeFixProvider
{
    /// <summary>The id of the error of the compiler for an argument name that no overload has.</summary>
    public const string NoSuchParameterId = "CS1739";

    /// <summary>The id of the error of the compiler for an argument of the wrong type.</summary>
    public const string CannotConvertId = "CS1503";

    /// <summary>The id of the error of the compiler for type arguments that it cannot infer.</summary>
    public const string CannotInferId = "CS0411";

    /// <summary>The key of the fix.</summary>
    public const string Key = "SodaFlow.RenameArguments";

    private const string AllTitle = "Rename the arguments that SodaFlow renamed";

    // A document that needs more rounds than this has an error that a rename does not cause.
    private const int MaxRounds = 32;

    private static readonly ImmutableArray<string> Ids =
        ImmutableArray.Create(item1: NoSuchParameterId, item2: CannotConvertId, item3: CannotInferId);

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds => Ids;

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => InRounds.Instance;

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
            if (CallAt(root: root, diagnostic: diagnostic) is not { } call)
            {
                continue;
            }

            Dictionary<SyntaxToken, string> renames = Renames(model: model, call: call, cancellation: cancellation);

            if (renames.Count == 0)
            {
                continue;
            }

            string title =
                renames.Count == 1
                    ? $"Rename the argument {renames.Keys.Single().ValueText} to {renames.Values.Single()}"
                    : AllTitle;

            context.RegisterCodeFix(
                action: CodeAction.Create(
                    title: title,
                    createChangedDocument: _ =>
                        Task.FromResult(document.WithSyntaxRoot(Rename(root: root, renames: renames))),
                    equivalenceKey: Key),
                diagnostic: diagnostic);
        }
    }

    // The call that has the argument of the report.
    private static InvocationExpressionSyntax? CallAt(SyntaxNode root, Diagnostic diagnostic) =>
        root.FindNode(span: diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
            .FirstAncestorOrSelf<InvocationExpressionSyntax>();

    // The new name of each named argument of the call that the table knows, by the token of its name.
    private static Dictionary<SyntaxToken, string> Renames(
        SemanticModel model,
        InvocationExpressionSyntax call,
        CancellationToken cancellation)
    {
        Dictionary<SyntaxToken, string> renames = [];

        IMethodSymbol[] methods =
        [
            .. model.GetMemberGroup(expression: call.Expression, cancellationToken: cancellation)
                .OfType<IMethodSymbol>()
        ];

        foreach (ArgumentSyntax argument in call.ArgumentList.Arguments)
        {
            if (argument.NameColon is not { } nameColon)
            {
                continue;
            }

            string oldName = nameColon.Name.Identifier.ValueText;

            // Where an overload still has the old name, the argument can be right as it is. Thus, the
            // fix renames it only when its type fits the parameter with the new name.
            bool oldNameStays = methods.Any(method => method.Parameters.Any(parameter => parameter.Name == oldName));

            ITypeSymbol? type =
                oldNameStays
                    ? model.GetTypeInfo(expression: argument.Expression, cancellationToken: cancellation).Type
                    : null;

            foreach (IMethodSymbol method in methods)
            {
                if (ArgumentRenames.NewName(method: method, oldName: oldName) is { } newName
                    && method.Parameters.FirstOrDefault(parameter => parameter.Name == newName) is { } renamed
                    && (!oldNameStays
                        || (type != null && Fits(type: type, parameter: renamed.Type, compilation: model.Compilation))))
                {
                    renames[nameColon.Name.Identifier] = newName;

                    break;
                }
            }
        }

        return renames;
    }

    // True when a value of the type can go to the parameter. A generic parameter, such as Cell<T>,
    // fits a type that is or derives from the same generic type, because the fix cannot know T.
    private static bool Fits(ITypeSymbol type, ITypeSymbol parameter, Compilation compilation)
    {
        if (parameter is INamedTypeSymbol { IsGenericType: true } generic)
        {
            INamedTypeSymbol definition = generic.OriginalDefinition;

            for (ITypeSymbol? current = type; current != null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(x: current.OriginalDefinition, y: definition))
                {
                    return true;
                }
            }

            return type.AllInterfaces.Any(i =>
                SymbolEqualityComparer.Default.Equals(x: i.OriginalDefinition, y: definition));
        }

        return parameter.TypeKind != TypeKind.TypeParameter
               && compilation.ClassifyConversion(source: type, destination: parameter).IsImplicit;
    }

    private static SyntaxNode Rename(SyntaxNode root, IReadOnlyDictionary<SyntaxToken, string> renames) =>
        root.ReplaceTokens(
            tokens: renames.Keys,
            computeReplacementToken: (old, _) =>
                SyntaxFactory.Identifier(leading: old.LeadingTrivia, text: renames[old], trailing: old.TrailingTrivia));

    // The fix of all. Each round renames each argument that a report of the compiler shows, and then
    // the document compiles again. A call in a lambda of a call with an error has no report until
    // the outer call binds.
    private sealed class InRounds : FixAllProvider
    {
        internal static readonly InRounds Instance = new();

        public override Task<CodeAction?> GetFixAsync(FixAllContext fixAllContext) =>
            Task.FromResult<CodeAction?>(
                CodeAction.Create(
                    title: AllTitle,
                    createChangedSolution: cancellation => FixAll(context: fixAllContext, cancellation: cancellation),
                    equivalenceKey: Key));

        private static async Task<Solution> FixAll(FixAllContext context, CancellationToken cancellation)
        {
            Solution solution = context.Solution;

            DocumentId[] documents =
                context.Scope switch
                {
                    FixAllScope.Document when context.Document != null => [context.Document.Id],
                    FixAllScope.Project => [.. context.Project.DocumentIds],
                    _ => [.. solution.Projects.SelectMany(static project => project.DocumentIds)]
                };

            foreach (DocumentId id in documents)
            {
                if (solution.GetDocument(id) is { } document)
                {
                    solution =
                        (await InRoundsOf(document: document, cancellation: cancellation).ConfigureAwait(false)).Project
                        .Solution;
                }
            }

            return solution;
        }

        private static async Task<Document> InRoundsOf(Document document, CancellationToken cancellation)
        {
            for (int round = 0; round < MaxRounds; round++)
            {
                if (await document.GetSyntaxRootAsync(cancellation).ConfigureAwait(false) is not { } root
                    || await document.GetSemanticModelAsync(cancellation).ConfigureAwait(false) is not { } model)
                {
                    break;
                }

                Dictionary<SyntaxToken, string> renames = [];

                IEnumerable<KeyValuePair<SyntaxToken, string>> found =
                    model.GetDiagnostics(cancellationToken: cancellation)
                        .Where(static diagnostic => Ids.Contains(diagnostic.Id))
                        .Select(diagnostic => CallAt(root: root, diagnostic: diagnostic))
                        .OfType<InvocationExpressionSyntax>()
                        .Distinct()
                        .SelectMany(call => Renames(model: model, call: call, cancellation: cancellation));

                foreach (KeyValuePair<SyntaxToken, string> rename in found)
                {
                    renames[rename.Key] = rename.Value;
                }

                if (renames.Count == 0)
                {
                    break;
                }

                document = document.WithSyntaxRoot(Rename(root: root, renames: renames));
            }

            return document;
        }
    }
}
