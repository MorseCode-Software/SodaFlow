using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SodaFlow.Analyzers.Timing;

/// <summary>
///     A package of this repository that a project of a workload references
///     at a published version, as the samples do.
/// </summary>
/// <param name="Id">The package id.</param>
/// <param name="Pinned">The version that the project references.</param>
/// <param name="NextRelease">
///     The version of the next release of the package
///     from this tree.
/// </param>
internal sealed partial record PinnedPackage(string Id, string Pinned, string NextRelease)
{
    /// <summary>The name of the notes file next to the project of each package.</summary>
    private const string NotesFileName = "PackageReleaseNotes.md";

    // The patterns of the project files that can have a PackageId.
    private static readonly string[] ProjectPatterns = ["*.csproj", "*.fsproj"];

    /// <summary>The major of the version that the project references.</summary>
    public int PinnedMajor => Major(this.Pinned);

    /// <summary>The major of the next release from this tree.</summary>
    public int ReleaseMajor => Major(this.NextRelease);

    /// <summary>
    ///     True when this tree releases a later major than the major that the
    ///     project references.
    /// </summary>
    public bool IsBehind => this.ReleaseMajor > this.PinnedMajor;

    /// <summary>
    ///     Reads each reference of the projects to a package of this
    ///     repository.
    /// </summary>
    /// <param name="repository">The root of the repository.</param>
    /// <param name="projects">The full paths of the project files.</param>
    /// <returns>
    ///     The pinned packages, in the order of the id. A package that two
    ///     projects pin at the same version occurs one time.
    /// </returns>
    public static ImmutableArray<PinnedPackage> Of(string repository, IEnumerable<string> projects)
    {
        ImmutableDictionary<string, string> releases = NextReleases(repository);

        return
        [
            .. projects
                .SelectMany(project =>
                    XDocument.Load(project)
                        .Descendants("PackageReference")
                        .Select(static reference =>
                            (Id: (string?)reference.Attribute("Include") ?? string.Empty, Reference: reference))
                        .Where(found => releases.ContainsKey(found.Id))
                        .Select(found =>
                            new PinnedPackage(
                                Id: found.Id,
                                Pinned: VersionOf(project: project, id: found.Id, reference: found.Reference),
                                NextRelease: releases[found.Id])))
                .Distinct()
                .OrderBy(keySelector: static package => package.Id, comparer: StringComparer.Ordinal)
                .ThenBy(keySelector: static package => package.Pinned, comparer: StringComparer.Ordinal)
        ];
    }

    // The next release of each package of this tree, by its id. The rule is that of NextReleaseOf in
    // build.cake, which Verify-Binary-Compatibility uses. The first line of the notes of a project
    // is the newest version. When the notes start a section for the next major, that line is the
    // next major. NextReleaseOf also uses the version of the last tag when it is higher. The app
    // reads the notes only. A tag is higher only for a release with no section in its notes.
    private static ImmutableDictionary<string, string> NextReleases(string repository) =>
        ProjectPatterns
            .SelectMany(pattern =>
                Directory.EnumerateFiles(
                    path: Path.Combine(path1: repository, path2: "src"),
                    searchPattern: pattern,
                    searchOption: SearchOption.AllDirectories))
            .Select(static project =>
                (Project: project,
                    Id: XDocument.Load(project).Descendants("PackageId").FirstOrDefault()?.Value ?? string.Empty))
            .Where(static found => found.Id.Length > 0)
            .GroupBy(keySelector: static found => found.Id, comparer: StringComparer.OrdinalIgnoreCase)
            .ToImmutableDictionary(
                keySelector: static group => group.Key,
                elementSelector: static group =>
                    group.Count() == 1
                        ? NewestInNotes(group.Single().Project)
                        : throw new InvalidOperationException(
                            $"More than one project has the package id {group.Key}: "
                            + string.Join(separator: ", ", values: group.Select(static found => found.Project))),
                keyComparer: StringComparer.OrdinalIgnoreCase);

    private static string NewestInNotes(string project)
    {
        string notes =
            Path.Combine(
                path1: Path.GetDirectoryName(project) ?? throw new ArgumentException($"No folder: {project}"),
                path2: NotesFileName);

        string newest =
            File.Exists(notes)
                ? File.ReadLines(notes).FirstOrDefault()?.Trim() ?? string.Empty
                : throw new FileNotFoundException(
                    message: $"The package of {project} has no {NotesFileName} next to its project.",
                    fileName: notes);

        return SemVer().IsMatch(newest)
            ? newest
            : throw new FormatException(
                $"The first line of {notes} is '{newest}', which is not a version. The newest section of the notes "
                + "starts with its version on a line of its own.");
    }

    // The lowest version of the reference. A plain version is the lowest version of a range in NuGet.
    private static string VersionOf(string project, string id, XElement reference)
    {
        string range =
            (string?)reference.Attribute("Version")
            ?? reference.Element("Version")?.Value
            ?? throw new InvalidOperationException($"The reference of {project} to {id} has no version.");

        string lowest = range.Trim().TrimStart('[', '(').Split(',')[0].TrimEnd(']', ')').Trim();

        return SemVer().IsMatch(lowest)
            ? lowest
            : throw new FormatException($"The reference of {project} to {id} has the version '{range}'.");
    }

    private static int Major(string version) =>
        int.Parse(
            s: version.Split('.')[0],
            style: NumberStyles.None,
            provider: CultureInfo.InvariantCulture);

    // The rule of IsSemVer in build.cake, for the first line of the notes.
    [GeneratedRegex(
        pattern: @"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)"
                 + "(?:-((?:0|[1-9][0-9]*|[0-9]*[a-zA-Z-][0-9a-zA-Z-]*)"
                 + @"(?:\.(?:0|[1-9][0-9]*|[0-9]*[a-zA-Z-][0-9a-zA-Z-]*))*))?"
                 + @"(?:\+([0-9a-zA-Z-]+(?:\.[0-9a-zA-Z-]+)*))?\z",
        options: RegexOptions.CultureInvariant)]
    private static partial Regex SemVer();
}
