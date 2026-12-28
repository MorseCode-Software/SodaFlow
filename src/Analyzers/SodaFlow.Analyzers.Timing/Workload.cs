using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SodaFlow.Analyzers.Timing;

/// <summary>
///     Code that the analyzer reads: the source files of one or more
///     projects, compiled as one assembly.
/// </summary>
/// <param name="Name">The name in the results.</param>
/// <param name="Projects">
///     The project files, relative to the root of the
///     repository.
/// </param>
internal sealed record Workload(string Name, ImmutableArray<string> Projects)
{
    // The assembly name of the compiled workload. The analyzer does not check an assembly of the
    // library, and it knows those assemblies by a name that starts with "SodaFlow". Thus, this name
    // must not start with "SodaFlow".
    private const string AssemblyName = "Timing.Workload";

    /// <summary>
    ///     The workloads of the check. Each one was in the timing by hand of the
    ///     analyzer, before this check existed.
    /// </summary>
    public static ImmutableArray<Workload> All { get; } =
    [
        new(Name: "SodaFlow.Tests", Projects: ["src/CSharp/SodaFlow.Tests/SodaFlow.Tests.csproj"]),
        new(
            Name: "Accounts and Bounce view models",
            Projects:
            [
                "samples/Accounts/SodaFlow.Samples.Accounts.ViewModels/SodaFlow.Samples.Accounts.ViewModels.csproj",
                "samples/Bounce/SodaFlow.Samples.Bounce.ViewModels/SodaFlow.Samples.Bounce.ViewModels.csproj"
            ]),
        new(Name: "SodaFlow.Core", Projects: ["src/SodaFlow.Core/SodaFlow.Core.csproj"]),
        new(
            Name: "SodaFlow.Collections.Tests",
            Projects: ["src/Collections/CSharp/SodaFlow.Collections.Tests/SodaFlow.Collections.Tests.csproj"])
    ];

    /// <summary>
    ///     Compiles the workload. The source files are the <c>Compile</c> items
    ///     of the projects, because each project lists its files.
    /// </summary>
    /// <param name="repository">The root of the repository.</param>
    /// <param name="references">
    ///     A folder with the library assemblies and the TUnit
    ///     assemblies. The output of the analyzer tests has all of them.
    /// </param>
    /// <returns>The compilation, which has no errors.</returns>
    public CSharpCompilation Compile(string repository, string references)
    {
        ImmutableArray<string> projects = this.ProjectFiles(repository);

        ImmutableHashSet<string> ownAssemblies =
        [
            .. projects.Select(static project => Path.GetFileNameWithoutExtension(project))
        ];

        return this.Compile(
            projects: projects,
            references: LibraryReferences(folder: references, ownAssemblies: ownAssemblies),
            against: "the libraries of this tree");
    }

    /// <summary>
    ///     Gives each package that a project of the workload pins at an earlier
    ///     major than the next release from this tree. The timing does not
    ///     time a workload with such a package.
    /// </summary>
    /// <param name="repository">The root of the repository.</param>
    /// <returns>
    ///     The packages, in the order of the id. There are none when the
    ///     timing times the workload.
    /// </returns>
    /// <remarks>
    ///     The samples pin published packages. During the work for a major, a
    ///     change that breaks the earlier major can break the code of the
    ///     samples against this tree. Their code then is not the code of a
    ///     consumer, and its time is not the time to compare. When the samples
    ///     move to the new major, the skip stops.
    /// </remarks>
    public ImmutableArray<PinnedPackage> PackagesBehind(string repository) =>
    [
        .. PinnedPackage.Of(repository: repository, projects: this.ProjectFiles(repository))
            .Where(static package => package.IsBehind)
    ];

    /// <summary>
    ///     Gives the project files of the workload.
    /// </summary>
    /// <param name="repository">The root of the repository.</param>
    /// <returns>The full path of each project file.</returns>
    public ImmutableArray<string> ProjectFiles(string repository) =>
    [
        .. this.Projects.Select(project => Path.GetFullPath(Path.Combine(path1: repository, path2: project)))
    ];

    /// <summary>
    ///     Compiles the workload against the packages that its projects pin, as
    ///     the build of the projects does, for a workload that the timing does
    ///     not time. Thus, a compile error that is not the change of major
    ///     still fails the timing.
    /// </summary>
    /// <param name="repository">The root of the repository.</param>
    /// <param name="behind">
    ///     The packages that <see cref="PackagesBehind" />
    ///     gives. There must be one or more.
    /// </param>
    /// <returns>The skip, with the reason.</returns>
    /// <remarks>
    ///     The restore of each project gives the assemblies of the pinned
    ///     packages. Measure-Analyzer of build.cake restores the projects
    ///     before the rounds.
    /// </remarks>
    public Skip CheckAgainstPinnedPackages(string repository, ImmutableArray<PinnedPackage> behind)
    {
        if (behind.IsEmpty)
        {
            throw new ArgumentException(message: "There is no package behind.", paramName: nameof(behind));
        }

        ImmutableArray<string> projects = this.ProjectFiles(repository);

        ImmutableArray<string> assemblies =
        [
            .. projects
                .SelectMany(project => this.PinnedAssemblies(repository: repository, project: project))
                .Distinct(StringComparer.Ordinal)
                .GroupBy(keySelector: static path => Path.GetFileName(path), comparer: StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                    group.Count() == 1
                        ? group.Single()
                        : throw new InvalidOperationException(
                            $"The projects of the workload {this.Name} restore more than one {group.Key}: "
                            + string.Join(separator: ", ", values: group)))
                .Order(StringComparer.Ordinal)
        ];

        _ = this.Compile(
            projects: projects,
            references: assemblies.Select(static path => MetadataReference.CreateFromFile(path)),
            against: "the packages that its projects pin");

        return new Skip(Workload: this.Name, Reason: Reason(behind));
    }

    // The reason of the skip, for the output and for the summary.
    private static string Reason(ImmutableArray<PinnedPackage> behind) =>
        string.Join(
            separator: ' ',
            values:
            [
                .. behind.Select(static package =>
                    $"Its projects pin {package.Id} {package.PinnedMajor}.x, and this tree releases "
                    + $"{package.NextRelease}."),
                "The timing measures it again when its projects move to "
                + ListOf(behind.Select(static package => $"{package.Id} {package.ReleaseMajor}.x"))
                + ".",
                "Its code compiles against the pinned packages with no errors."
            ]);

    // A list in a sentence, with an Oxford comma.
    private static string ListOf(IEnumerable<string> items) =>
        items.ToImmutableArray() switch
        {
            [] => throw new ArgumentException(message: "The list is empty.", paramName: nameof(items)),
            [var one] => one,
            [var first, var second] => $"{first} and {second}",
            [.. var others, var last] => string.Join(separator: ", ", values: others) + ", and " + last
        };

    private CSharpCompilation Compile(
        ImmutableArray<string> projects,
        IEnumerable<MetadataReference> references,
        string against)
    {
        // The language version is Preview because the Roslyn of this app is older than C# 14, which
        // the projects use. The compilation has no symbols of the target frameworks of the projects.
        CSharpParseOptions parseOptions = new(languageVersion: LanguageVersion.Preview);

        ImmutableArray<SyntaxTree> trees =
        [
            .. projects
                .SelectMany(static project => SourceFiles(project))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(file =>
                    CSharpSyntaxTree.ParseText(
                        text: File.ReadAllText(file),
                        options: parseOptions,
                        path: file))
        ];

        CSharpCompilation compilation =
            CSharpCompilation.Create(
                assemblyName: AssemblyName,
                syntaxTrees: trees,
                references: [.. PlatformReferences(), .. references],
                options: new CSharpCompilationOptions(
                    outputKind: OutputKind.DynamicallyLinkedLibrary,
                    nullableContextOptions: NullableContextOptions.Enable,
                    allowUnsafe: true));

        // A workload that does not compile is not the code of the project. Thus, the analyzer reads
        // code that a consumer cannot have, and its time is not the time to compare.
        ImmutableArray<Diagnostic> errors =
        [
            .. compilation.GetDiagnostics()
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
        ];

        return errors.Length > 0
            ? throw new InvalidOperationException(
                $"The workload {this.Name} has {errors.Length} compile errors against {against}. "
                + $"The first is: {errors[0]}")
            : compilation;
    }

    // The compile assemblies of each package in the restore of a project. The restore writes them to
    // project.assets.json, with the folders of the packages.
    private IEnumerable<string> PinnedAssemblies(string repository, string project)
    {
        string folder = Path.GetDirectoryName(project) ?? throw new ArgumentException($"No folder: {project}");
        string assetsFile = Path.Combine(path1: folder, path2: "obj", path3: "project.assets.json");

        string restore =
            $"Run \"dotnet restore {project}\". Measure-Analyzer of build.cake does it before the rounds.";

        if (!File.Exists(assetsFile))
        {
            throw new FileNotFoundException(
                message: $"The workload {this.Name} compiles against the packages that its projects pin, and "
                         + $"nothing restored {project}. {restore}",
                fileName: assetsFile);
        }

        string framework =
            XDocument.Load(project).Descendants("TargetFramework").FirstOrDefault()?.Value
            ?? throw new InvalidOperationException($"{project} has no TargetFramework.");

        using JsonDocument assets = JsonDocument.Parse(File.ReadAllText(assetsFile));
        JsonElement root = assets.RootElement;

        JsonElement target =
            root.GetProperty("targets").TryGetProperty(propertyName: framework, value: out JsonElement found)
                ? found
                : throw new InvalidOperationException($"The restore of {project} has no {framework}. {restore}");

        ImmutableHashSet<string> libraries =
        [
            .. target.EnumerateObject().Select(static library => library.Name.ToUpperInvariant())
        ];

        // A restore before a change of a pinned version has the earlier version.
        PinnedPackage? missing =
            PinnedPackage.Of(repository: repository, projects: [project])
                .FirstOrDefault(package => !libraries.Contains($"{package.Id}/{package.Pinned}".ToUpperInvariant()));

        if (missing is not null)
        {
            throw new InvalidOperationException(
                $"The restore of {project} has no {missing.Id} {missing.Pinned}, which the project pins. " + restore);
        }

        ImmutableArray<string> packageFolders =
        [
            .. root.GetProperty("packageFolders").EnumerateObject().Select(static packageFolder => packageFolder.Name)
        ];

        JsonElement paths = root.GetProperty("libraries");

        return
        [
            .. target.EnumerateObject()
                .Where(static library =>
                    library.Value.TryGetProperty(propertyName: "type", value: out JsonElement type)
                    && type.GetString() == "package"
                    && library.Value.TryGetProperty(propertyName: "compile", value: out _))
                .SelectMany(library =>
                    library.Value.GetProperty("compile")
                        .EnumerateObject()
                        // An empty folder of a package has the file "_._", which is not an assembly.
                        .Where(static asset => Path.GetFileName(asset.Name) != "_._")
                        .Select(asset =>
                            Path.Combine(
                                path1: paths.GetProperty(library.Name).GetProperty("path").GetString()
                                       ?? throw new InvalidOperationException($"No path: {library.Name}"),
                                path2: asset.Name)))
                .Select(asset =>
                    packageFolders
                        .Select(packageFolder => Path.GetFullPath(Path.Combine(path1: packageFolder, path2: asset)))
                        .FirstOrDefault(File.Exists)
                    ?? throw new FileNotFoundException(
                        message: $"The restore of {project} names {asset}, and no package folder has it. {restore}",
                        fileName: asset))
        ];
    }

    private static IEnumerable<string> SourceFiles(string project)
    {
        string folder = Path.GetDirectoryName(project) ?? throw new ArgumentException($"No folder: {project}");

        // Each Compile item, also one with a condition. The conditions of these projects select
        // files for a target framework that this compilation does not have.
        return XDocument.Load(project)
            .Descendants("Compile")
            .Select(static item => (string?)item.Attribute("Include"))
            .OfType<string>()
            // MSBuild accepts a backslash on each system, but .NET on Linux does not.
            .Select(static include => include.Replace(oldChar: '\\', newChar: Path.DirectorySeparatorChar))
            .Select(include => Path.GetFullPath(Path.Combine(path1: folder, path2: include)));
    }

    private static IEnumerable<MetadataReference> PlatformReferences() =>
        ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
        .Split(separator: Path.PathSeparator, options: StringSplitOptions.RemoveEmptyEntries)
        .Select(static path => MetadataReference.CreateFromFile(path));

    private static IEnumerable<MetadataReference> LibraryReferences(
        string folder,
        ImmutableHashSet<string> ownAssemblies) =>
        Directory.GetFiles(path: folder, searchPattern: "*.dll")
            .Where(static path =>
                Path.GetFileName(path).StartsWith(value: "SodaFlow", comparisonType: StringComparison.Ordinal)
                || Path.GetFileName(path).StartsWith(value: "TUnit", comparisonType: StringComparison.Ordinal))
            .Where(static path =>
                !Path.GetFileName(path)
                    .StartsWith(value: "SodaFlow.Analyzers", comparisonType: StringComparison.Ordinal))
            // A workload does not reference the assembly of its own source. SodaFlow.Core is one.
            .Where(path => !ownAssemblies.Contains(Path.GetFileNameWithoutExtension(path)))
            .Order(StringComparer.Ordinal)
            .Select(static path => MetadataReference.CreateFromFile(path));
}
