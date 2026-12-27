using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Analyzers.Tests;

/// <summary>
///     Holds the help link of each rule to the pages under <c>docs</c>. An IDE
///     opens the link from the id of a report.
/// </summary>
internal sealed partial class HelpLinkTests
{
    private const string Site = "https://morsecode-software.github.io/SodaFlow/";

    [Test]
    public async Task EachRuleLinksToASectionThatNamesIt()
    {
        IReadOnlyList<DiagnosticDescriptor> rules =
        [
            .. new LoopReadAnalyzer().SupportedDiagnostics,
            .. new ListenerAnalyzer().SupportedDiagnostics,
            .. new CallbackAnalyzer().SupportedDiagnostics
        ];

        await Assert.That(rules).IsNotEmpty();

        foreach (DiagnosticDescriptor rule in rules)
        {
            await Assert.That(rule.HelpLinkUri).StartsWith(Site);

            string[] parts = rule.HelpLinkUri[Site.Length..].Split('#');
            string page = await File.ReadAllTextAsync(Path.Combine(path1: Docs(), path2: Path.ChangeExtension(path: parts[0], extension: "md")));

            await Assert.That(Section(page: page, anchor: parts[1])).Contains(rule.Id);
        }
    }

    // The text of the section whose heading gives the anchor, up to the next heading. Empty when no heading does.
    private static string Section(string page, string anchor) =>
        HeadingStart()
            .Split(page.ReplaceLineEndings("\n"))
            .FirstOrDefault(section => AnchorOf(section.Split('\n')[0]) == anchor)
        ?? string.Empty;

    // The anchor that the site gives a heading: lowercase, with a hyphen for each space and no punctuation.
    private static string AnchorOf(string heading) =>
        Punctuation().Replace(input: heading.ToLowerInvariant(), replacement: string.Empty).Replace(oldChar: ' ', newChar: '-');

    [GeneratedRegex(pattern: "^#+ ", options: RegexOptions.Multiline)]
    private static partial Regex HeadingStart();

    [GeneratedRegex("[^a-z0-9 -]")]
    private static partial Regex Punctuation();

    private static string Docs()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            string docs = Path.Combine(path1: directory.FullName, path2: "docs");

            if (File.Exists(Path.Combine(path1: docs, path2: "docfx.json")))
            {
                return docs;
            }
        }

        throw new InvalidOperationException("No folder above the tests has docs/docfx.json.");
    }
}
