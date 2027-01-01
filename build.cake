// Build script for the .NET implementation under src.
//
// The steps live here rather than in the workflow that calls them, and so does the reasoning behind
// each one, because a change to a step and a change to its explanation should be the same edit.
// What is left to the workflow is the part that is genuinely the CI system's: which machine to run
// on, what the environment holds, what to keep, and what to report where.
//
// Run it locally with:
//
//     dotnet tool restore
//     dotnet cake
//
// which restores, builds, tests, packs, checks the packages against the published ones, tests again
// with coverage, and runs the inspection. Publishing is deliberately not part of the default target;
// see the Publish task.
//
// On CI the tasks are driven one phase at a time, with --exclusive, so that a failure is
// attributed to the phase it happened in rather than all of them reading as a build failure. The
// dependencies below are therefore what a local run follows, not what CI relies on; keep them
// accurate anyway, since `dotnet cake --target=Pack` on a clean tree has to work.
//
// .github/workflows/build.yml is what drives them that way. It used to be that and appveyor.yml
// both, running the same targets on the same commits while the two were compared; Actions won, on
// queue time above all, and AppVeyor is gone. Nothing in this file knows which CI is running it any
// more, which is the state it was always meant to reach.
//
// Package versions are NOT set here. Each packable project derives its own version from git tags
// via MinVer (see src/Directory.Build.props), so pushing sodaflow-async-2.1.0 releases only
// SodaFlow.Async and leaves every other package on its own last tag.

// Reading the SARIF only. Nothing here reports it: the workflow hands the same file to code
// scanning. Keeping these two to the reading half is what lets them track the Cake version rather
// than being held at 5.9.1 to agree with a reporting addin that has no Cake 6 release.
#addin nuget:?package=Cake.Issues&version=6.0.0
#addin nuget:?package=Cake.Issues.Sarif&version=6.0.0

// Verify-Binary-Compatibility reads the published assemblies and the packed ones with this library. It reads an
// assembly as data and does not load it. Thus, one process reads the assemblies of each target framework, and two
// assemblies with the same name do not collide.
#addin nuget:?package=Mono.Cecil&version=0.11.6

using Mono.Cecil;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

var target = Argument("target", "Default");
var configuration = Argument("configuration", "Release");

// Which sample Inspect-Sample looks at. Empty for every other target.
var sampleName = Argument("sample", string.Empty);

var solution = File("./src/SodaFlow.slnx");
var artifactsDirectory = Directory("./artifacts");
var testResultsDirectory = Directory("./test-results");
var coverageDirectory = Directory("./coverage");
var inspectionDirectory = Directory("./inspection");
// Where inspectcode keeps its analysis caches, named explicitly so they land somewhere stable
// rather than in a temporary directory it picks itself. That is what makes them worth keeping
// between runs: a cold inspection of this solution takes 135 seconds and a warm one 26, and even a
// cache taken from before a source edit comes in at 36 - it revalidates the sources that changed
// rather than trusting itself.
//
// It does not revalidate against the settings, which was found by measuring rather than assumed.
// After code style preferences were added to the rule set, a warm cache reported 11 findings - the
// rules whose severity had changed - where a cold one reported 2,401. Severities are applied when
// the report is written; the analysis underneath was still the one made under the old preferences.
// So the caches live a level down, in a directory named for the settings they were built under. See
// InspectionCacheFor.
//
// Deliberately not inspectionDirectory: that one is cleaned at the start of every inspection,
// which is exactly what must not happen to this.
var inspectionCacheDirectory = Directory("./.inspectcode-cache");
// The size in bytes above which inspectcode leaves a C# file out of the usage analysis of the
// solution. Such a file still gets its local findings. But the analysis does not see its uses of
// other members, and it does not look for unused declarations in it. Thus a member that only this
// file uses is reported as never used, and an unused member of the file is not reported. The report
// does not tell about this. Measurements with inspectcode 2026.2.1 (G126) found that a file of
// 300,001 bytes was in the analysis, and a file of 303,001 bytes was not. Comment lines count.
// The settings PerformanceThresholdSettings/AnalysisFileSizeThreshold and ContentFileThreshold
// did not change the limit when the solution .DotSettings file set them. A severity in the same
// file had an effect. The guard also applies the limit to F# files as a precaution. F# was not
// measured.
const long InspectedFileSizeLimit = 300_000;

// Each compiled file that can be larger than the limit, with the reason. See VerifyInspectedFileSizes.
var largeFilesThatTheInspectionMayLeaveOut = new Dictionary<string, string>(StringComparer.Ordinal)
{
    ["src/Analyzers/SodaFlow.Analyzers.Tests/LoopReadAnalyzerTests.Expected.cs"] =
        "it holds only the dictionary of the rules that each shape of the analyzer tests expects. It uses no "
        + "member of the repository, and it declares only that dictionary.",
};

// Where Time-Analyzer puts the worktree of its baseline, the analyzer files, and the results.
var timingDirectory = Directory("./analyzer-timing");
var timingResults = timingDirectory + Directory("results");
var timingProject = File("./src/Analyzers/SodaFlow.Analyzers.Timing/SodaFlow.Analyzers.Timing.csproj");
// The canonical inspection settings, and the only ones CI reads. Rider pairs a .DotSettings file
// with the solution beside it, so every solution needs a copy of its own; CI is under no such
// constraint and points every inspection here. The copies therefore exist for the editor alone,
// which is what makes them worth guarding: drift between them is drift between what CI enforces
// and what Rider shows, and that disagreement is the thing this whole setup exists to prevent.
var inspectionSettings = File("./src/SodaFlow.sln.DotSettings");

// The breaks of the public API that a person accepted, and the page that explains those of a major version. See
// Verify-Public-Api.
var apiBreaksFile = File("./src/ApiBreaks.txt");
var upgradeGuide = File("./docs/docs/upgrading.md");

// The editor-only copies, which must match it byte for byte.
var mirroredInspectionSettings = new[]
{
    File("./samples/Counter/SodaFlow.Samples.Counter.sln.DotSettings"),
    File("./samples/Search/SodaFlow.Samples.Search.sln.DotSettings"),
    File("./samples/Bounce/SodaFlow.Samples.Bounce.sln.DotSettings"),
    File("./samples/Accounts/SodaFlow.Samples.Accounts.sln.DotSettings"),
    File("./samples/FSharpCounter/SodaFlow.Samples.FSharpCounter.sln.DotSettings"),
};
// Overridable so that a release can be rehearsed against a local folder feed - pass
// --tag=<tag> --nuget-source=<path> - without the rehearsal being one typo away from a real publish.
// Publish refuses a URL for a rehearsal. nuget.org does not allow a version to be deleted or reused,
// so the default being the only reachable value was worth giving up.
var nugetSource = Argument("nuget-source", "https://api.nuget.org/v3/index.json");

//////////////////////////////////////////////////////////////////////
// SETUP
//////////////////////////////////////////////////////////////////////

Setup(context =>
{
    Information("Building SodaFlow in {0}.", configuration);
});

//////////////////////////////////////////////////////////////////////
// TASKS
//////////////////////////////////////////////////////////////////////

Task("Info")
    .Description("Prints the SDK the build is running against.")
    .Does(() =>
{
    // Worth having in the log: a version difference between the agent and a developer's machine is
    // the first thing to check when a build reproduces locally but not on CI.
    var exitCode = StartProcess("dotnet", new ProcessSettings { Arguments = "--info" });
    if (exitCode != 0)
    {
        throw new Exception($"dotnet --info failed with exit code {exitCode}.");
    }
});

Task("Restore")
    .Description("Restores every project in the solution.")
    .IsDependentOn("Info")
    .Does(() =>
{
    // Every project here is SDK-style, so a plain restore covers all of them and there is nothing
    // left for nuget.exe to handle that this does not.
    DotNetRestore(solution);
});

Task("Build")
    .Description("Builds the solution.")
    .IsDependentOn("Verify-Inspection-Settings")
    .IsDependentOn("Verify-Compile-Items")
    .IsDependentOn("Verify-Inspected-File-Sizes")
    .IsDependentOn("Verify-FSharp-Format")
    .IsDependentOn("Restore")
    .Does(() =>
{
    // dotnet build rather than msbuild: with no legacy projects left there is no longer a reason to
    // reach for the one tool that could build both, and this handles the console benchmark too.
    DotNetBuild(
        solution,
        new DotNetBuildSettings
        {
            Configuration = configuration,
            NoRestore = true,
            // -warnaserror. No library or test project under src sets TreatWarningsAsErrors, and the
            // inspection does not read F# code. Thus, without this, an F# warning or a NuGet warning can
            // merge.
            MSBuildSettings = new DotNetMSBuildSettings { TreatAllWarningsAs = MSBuildTreatAllWarningsAs.Error },
        });
});

Task("Test")
    .Description("Runs every test project, with no coverage, as an application runs the libraries.")
    .IsDependentOn("Build")
    .Does(() =>
{
    CleanDirectory(testResultsDirectory);

    // One run over the solution. The test projects run on Microsoft.Testing.Platform rather than
    // VSTest - global.json selects it - so each of them builds into an executable that hosts its own
    // run, and dotnet test starts them. Everything after the -- is theirs rather than the SDK's,
    // which is why none of it is expressed through DotNetTestSettings.
    //
    // SodaFlow.Benchmarks and SodaFlow.Benchmarks.Blotter contribute no tests: each is a console
    // application driving BenchmarkDotNet, not a test project, and the run does not mind.
    //
    // This run collects no coverage. Coverage instruments the shipped assemblies, and the
    // instrumentation changes what the JIT inlines, how long an object stays live, and how threads
    // interleave. An application runs the libraries with no instrumentation. Thus, this run is the
    // one that decides if a change passes, and Test-Coverage runs the tests again for the report
    // (G60). A test that passed only with coverage hid a defect of its own (B76).
    var resultsDirectory = MakeAbsolute(testResultsDirectory).FullPath;

    DotNetTest(
        solution,
        new DotNetTestSettings
        {
            Configuration = configuration,
            NoBuild = true,
            ArgumentCustomization = args => args
                .Append("--")
                .Append("--results-directory").AppendQuoted(resultsDirectory)
                .Append("--report-trx"),
        });

    // --report-trx writes one file per test project per framework, named for both. Nothing is done
    // with them here: the workflow uploads them as an artifact, and test-report.yml turns them into
    // a check run listing every test. This file produces them and stops, which is the line it draws
    // everywhere - build steps here, reporting surfaces in the workflow that has one.
});

Task("Test-Coverage")
    .Description("Runs every test project again, collecting coverage as it goes.")
    .IsDependentOn("Build")
    .Does(() =>
{
    CleanDirectory(coverageDirectory);

    // The same run as Test, with coverage. A test that fails here and passes in Test still fails
    // the build: it depends on the instrumentation, which is a defect of the test (B76).
    //
    // Collection is still the Microsoft Code Coverage collector, reached now through
    // Microsoft.Testing.Extensions.CodeCoverage, which arrives with TUnit. It writes Cobertura
    // directly - the format the Coveralls reporter accepts - so nothing has to be converted and
    // nothing merged. Scoping and exclusions live in coverage.runsettings, which the platform takes
    // unchanged: --coverage-settings reads the same file --settings used to.
    //
    // Three earlier approaches are recorded so they are not retried blindly. The NUnit console
    // runner under OpenCover profiled cleanly but took close to ten minutes here and failed tests
    // that pass under dotnet test. OpenCover wrapped around dotnet test hangs, because dotnet.exe
    // is a CoreCLR host and OpenCover's profiler is a .NET Framework CLR profiler.
    //
    // Coverlet broke the F# suite, whose assemblies compiled against FSharp.Core 4.5.0.0 while
    // 10.0.0.0 was deployed; its instrumentation did not honor the binding redirect. That
    // particular reason is gone - every project here now compiles against the FSharp.Core it
    // deploys - so Coverlet is untried rather than ruled out. Nothing has been measured about it
    // since, and the collector in use costs nothing to keep.
    var resultsDirectory = MakeAbsolute(coverageDirectory).FullPath;
    var coverageSettings = MakeAbsolute(File("./coverage.runsettings")).FullPath;

    DotNetTest(
        solution,
        new DotNetTestSettings
        {
            Configuration = configuration,
            NoBuild = true,
            ArgumentCustomization = args => args
                .Append("--")
                .Append("--results-directory").AppendQuoted(resultsDirectory)
                .Append("--coverage")
                .Append("--coverage-output-format").Append("cobertura")
                .Append("--coverage-settings").AppendQuoted(coverageSettings)
                .Append("--report-trx"),
        });

    // The trx files of this run go into the coverage artifact only. Test makes the ones that
    // test-report.yml reads.

    // Checked here, where the reports are made, rather than wherever they are next read. Sending
    // them to Coveralls is the workflow's job now, and a run that submitted nothing because nothing
    // was written would look exactly like a build that got faster - so the check belongs to the step
    // that was supposed to produce them, and fails it.
    //
    // Not a recursive glob, and that matters to whoever globs these next: the collector writes every
    // report twice, once here and once under a machine-and-timestamp directory in the layout VSTest
    // used. The two copies are byte for byte the same file, so a `**` pattern finds every report
    // twice and submits it twice. .github/workflows/build.yml globs the same way for the same
    // reason.
    //
    // There is more than one report even so. A solution-level run writes one per test project per
    // framework, each covering only the assemblies that project touched, which is why they all have
    // to go up together rather than one standing in for the rest.
    var reports = GetFiles($"{coverageDirectory.Path}/*.cobertura.xml")
        .OrderBy(r => r.FullPath, StringComparer.Ordinal)
        .ToList();

    if (reports.Count == 0)
    {
        throw new Exception("No Cobertura report was produced.");
    }

    Information("Coverage reports ({0}):", reports.Count);
    foreach (var report in reports)
    {
        Information("  {0}", report.FullPath);
    }
});

// Some checks of the libraries are in a Debug build only: the methods with [Conditional("DEBUG")] in EntryPriorityQueue
// of SodaFlow.Core and in CollectionViewChange of SodaFlow.Collections.Core. They cost too much for a release. Each other
// target here builds Release, thus without this one no CI job runs them (G80).
//
// The three projects are the ones whose tests go through these checks the most. Some tests in
// the other projects count allocations or look for dead objects. Such a test needs optimized code, and fails in Debug.
// Thus, this is a list of projects and not the solution. net10.0 only: the checks are the same code on each target.
//
// The restore is that of Restore, because a lock file does not depend on the configuration.
Task("Test-Debug-Checks")
    .Description("Runs the tests of the core and of the collections in Debug, for the checks that only a Debug build has.")
    .IsDependentOn("Restore")
    .Does(() =>
{
    var projects = new[]
    {
        "./src/CSharp/SodaFlow.Tests.Internal/SodaFlow.Tests.Internal.csproj",
        "./src/Collections/SodaFlow.Core.Collections.Tests/SodaFlow.Core.Collections.Tests.csproj",
        "./src/Collections/CSharp/SodaFlow.Collections.Tests/SodaFlow.Collections.Tests.csproj",
    };

    foreach (var project in projects)
    {
        DotNetTest(
            project,
            new DotNetTestSettings
            {
                Configuration = "Debug",
                Framework = "net10.0",
                NoRestore = true,
                PathType = DotNetTestPathType.Project,
            });
    }
});

Task("Pack")
    .Description("Packs every publishable project.")
    .IsDependentOn("Test")
    .Does(() =>
{
    CleanDirectory(artifactsDirectory);

    // One pack over the whole solution. It packs the publishable projects and skips the test and
    // benchmark ones, each of which sets IsPackable false. That used to be inferred for the test
    // projects, from the reference to Microsoft.NET.Test.Sdk the SDK reads as IsTestProject; moving
    // to Microsoft.Testing.Platform removed that reference, so every one of them now says so.
    DotNetPack(
        solution,
        new DotNetPackSettings
        {
            Configuration = configuration,
            OutputDirectory = artifactsDirectory,
            // -warnaserror, as in the Build task. A pack warning is about the package that ships, and
            // without this it fails nothing. src/Directory.Build.props turns NU5104 off, which each
            // package with a range on a package of this repository gets for the ceiling of the range.
            MSBuildSettings = new DotNetMSBuildSettings { TreatAllWarningsAs = MSBuildTreatAllWarningsAs.Error },
        });

    VerifyAnalyzerFolder(PackageFileOf("SodaFlow"));

    // A tag build publishes only the package that its tag names. Thus, the check of a stable package
    // that needs a prerelease applies to that package only. Each other package of a tag build has a
    // stable version. Without this limit, a prerelease tag of a package that they use stops the build.
    // --tag gives a rehearsal the check of a tag build.
    //
    // A build without a tag checks each package, but it only warns. MinVerIgnoreHeight gives each
    // package the version of its newest tag. Thus, after a prerelease tag, each stable package that
    // uses that package depends on the prerelease, and the check finds it in each such build. Such a
    // build publishes nothing. Before, the check failed it. Thus, a prerelease tag stopped the Build
    // workflow of main and of each pull request until a later stable tag.
    var releaseTag = ReleaseTag();
    var releasedPackageId = string.IsNullOrEmpty(releaseTag)
        ? null
        : PackageOfTag(releaseTag, PackagesByPrefix()).Id;

    var refused = new List<string>();
    var prereleaseDependencies = new List<string>();
    foreach (var package in GetFiles($"{artifactsDirectory.Path}/*.nupkg").OrderBy(p => p.FullPath))
    {
        Information(package.GetFilename().FullPath);
        refused.AddRange(
            VersionsThatNuGetOrgRefuses(package).Select(version => $"  {package.GetFilename()}: {version}"));

        var nuspec = NuspecOf(package);
        var isReleased = releasedPackageId == null ||
            string.Equals(NuspecValue(nuspec, "id"), releasedPackageId, StringComparison.OrdinalIgnoreCase);
        if (isReleased && !IsPrerelease(NuspecValue(nuspec, "version")))
        {
            prereleaseDependencies.AddRange(
                DependenciesOf(package)
                    .Where(dependency => IsPrerelease(dependency.Version))
                    .Select(dependency => $"  {package.GetFilename()}: {dependency.Id} {dependency.Version}"));
        }
    }

    // The check of NU5104, which is off, on the lowest version of each range. A stable package must
    // not need a prerelease: a restore of the stable package then brings in the prerelease.
    if (prereleaseDependencies.Count > 0)
    {
        var message =
            "A package with a stable version depends on a prerelease version:" + Environment.NewLine +
            string.Join(Environment.NewLine, prereleaseDependencies);

        if (releasedPackageId != null)
        {
            throw new Exception(message);
        }

        Warning(
            message + Environment.NewLine +
            "This build has no tag and publishes nothing. A tag build of each of these packages fails.");
    }

    // A push to a folder, as in a rehearsal, does not check the versions. nuget.org does, and refuses
    // the push. Thus, this check finds it before a tag.
    if (refused.Count > 0)
    {
        throw new Exception(
            "nuget.org refuses a package whose nuspec has one of these versions:" + Environment.NewLine +
            string.Join(Environment.NewLine, refused));
    }
});

// The one check here that compiles the libraries the way an app with native AOT does. The trim and
// AOT analyzers run in the build of each library and cannot see a generic type that nests in itself:
// the native AOT compiler stops such an expansion at a depth, reports IL3054, and leaves code that
// throws if it runs. Only the compile of an app finds that, because the compiler makes just the code
// the app reaches.
//
// The project sets TreatWarningsAsErrors, so any warning from the compiler fails the publish, and the
// app returns the number of its own checks that failed, so a wrong result fails the run.
//
// Not a dependency of Build or of Default. The link step needs the C++ build tools, which the CI
// image has and a developer's machine may not, and a target that fails for a missing tool on the way
// to every local build would teach people to stop running it.
Task("Verify-Native-Aot")
    .Description("Publishes the native AOT check app, with every warning as an error, and runs it.")
    .IsDependentOn("Build")
    .Does(() =>
{
    var projectDirectory = Directory("./src/CSharp/SodaFlow.NativeAotCheck");
    var project = projectDirectory + File("SodaFlow.NativeAotCheck.csproj");

    // Under the project's own bin, which is ignored already, and not under artifacts, which Pack
    // cleans and the workflow uploads.
    var output = projectDirectory + Directory("bin/publish");

    CleanDirectory(output);

    DotNetPublish(
        project,
        new DotNetPublishSettings
        {
            Configuration = configuration,
            OutputDirectory = output,
            NoRestore = true,
        });

    var exitCode = StartProcess(output + File("SodaFlow.NativeAotCheck.exe"));

    if (exitCode != 0)
    {
        throw new CakeException($"The native AOT check app failed {exitCode} of its checks. Its output is above.");
    }
});

// The time of the loop analyzer of this tree against the time of the analyzer of another commit,
// over the same code. The app src/Analyzers/SodaFlow.Analyzers.Timing does the measurement. These
// targets build the two analyzers and run the app. Time-Analyzer measures on this machine and then
// gives the result. Measure-Analyzer only measures, into analyzer-timing/results. Compare-Analyzer
// gives the result from the measurements of each job in a folder.
// .github/workflows/analyzer-timing.yml runs Measure-Analyzer on a pull request, in a job for each
// runner, with the base of the pull request as the baseline. Then it runs Compare-Analyzer on the
// measurements of all the jobs.
//
// There are three sides. "base" is the analyzer of the baseline. "candidate" is the analyzer of this
// tree. "control" is a second copy of the base analyzer, thus its difference from the base is noise
// only. The check fails when the candidate is slower than the base by more than the threshold and
// the floor, or when the control is. See Comparison.cs in the app for the statistics.
//
// Each round is a new process, and all three sides run in it, in turns. DOTNET_TieredPGO=0, because
// with profile-guided optimization the JIT can make different code for the same method from one
// process to the next.
//
// The defaults come from a calibration on ubuntu-latest and windows-latest, with three jobs for
// each runner in which all three sides were one analyzer. With 4 rounds of 6 passes, the largest
// difference that noise made was 2.5% on SodaFlow.Tests and on the view models, and 3.0% or
// 0.06 ms on the two small workloads. Thus, the threshold is 5%, and the floor of 0.25 ms keeps a
// workload of 1 to 3 ms from failing on noise. An analyzer that did each walk two times was 34% to
// 40% slower on SodaFlow.Tests and on the view models. The pull request that added this target has
// the full numbers.
//
// That calibration measured the noise of one run, and the control of each run shows that noise. It
// did not measure the effect of the runner on the ratio of two different analyzers. In Round 5 of
// the loop analyzer (AO13), the same two analyzers ran on different runners. The control of each
// run changed by less than 2%. But the slowdown of the view models was 3.5% on one runner and 8.0%
// on a different one. Thus, one runner cannot give a result for a limit of 5%. The workflow uses
// the median of its jobs, and each job is a different runner. Comparison.cs in the app has the
// rule. Time-Analyzer has one job, and the median of one job is the figure of that job.
Task("Time-Analyzer")
    .Description("Compares the time of the loop analyzer of this tree with that of --baseline=<ref>.")
    .IsDependentOn("Measure-Analyzer")
    .Does(() => CompareAnalyzerTiming(jobs: new[] { MakeAbsolute(timingResults) }));

Task("Measure-Analyzer")
    .Description("Measures the loop analyzers of this tree and of --baseline=<ref>, and does not decide.")
    .Does(() =>
{
    var baseline = Argument("baseline", "origin/main");
    var rounds = Argument("rounds", 4);
    var runs = Argument("runs", 6);
    var warmUp = Argument("warm-up", 2);

    var root = MakeAbsolute(timingDirectory);
    var baselineTree = root.Combine("baseline");
    var results = MakeAbsolute(timingResults);
    var sides = root.Combine("sides");

    RemoveBaselineTree(baselineTree);
    EnsureDirectoryExists(root);
    CleanDirectory(root);

    try
    {
        Git($"worktree add --detach \"{baselineTree.FullPath}\" {baseline}");

        // The baseline gets only its analyzer built. The code that the analyzers read, and the
        // libraries it compiles against, come from this tree, thus both sides read the same code.
        var analyzerProject = "src/Analyzers/SodaFlow.Analyzers/SodaFlow.Analyzers.csproj";
        var analyzerOutput = $"src/Analyzers/SodaFlow.Analyzers/bin/{configuration}/netstandard2.0/SodaFlow.Analyzers.dll";
        var build = new DotNetBuildSettings { Configuration = configuration };

        DotNetBuild(baselineTree.CombineWithFilePath(analyzerProject).FullPath, build);

        // The analyzer tests reference the candidate analyzer and every library, thus their output
        // has the assemblies that the workloads compile against.
        DotNetBuild("./src/Analyzers/SodaFlow.Analyzers.Tests/SodaFlow.Analyzers.Tests.csproj", build);
        DotNetBuild(timingProject.Path.FullPath, build);

        var baseFile = baselineTree.CombineWithFilePath(analyzerOutput);
        var sideFiles = new[]
        {
            (Name: "base", Source: baseFile),
            (Name: "candidate", Source: MakeAbsolute(File($"./{analyzerOutput}").Path)),
            (Name: "control", Source: baseFile),
        };

        foreach (var side in sideFiles)
        {
            var folder = sides.Combine(side.Name);
            EnsureDirectoryExists(folder);
            CopyFileToDirectory(side.Source, folder);
        }

        EnsureDirectoryExists(results);
        var tool = MakeAbsolute(File($"./src/Analyzers/SodaFlow.Analyzers.Timing/bin/{configuration}/net10.0/SodaFlow.Analyzers.Timing.dll"));
        var references = MakeAbsolute(Directory($"./src/Analyzers/SodaFlow.Analyzers.Tests/bin/{configuration}/net11.0"));

        for (var round = 1; round <= rounds; round++)
        {
            var arguments = new ProcessArgumentBuilder()
                .AppendQuoted(tool.FullPath)
                .Append("measure")
                .Append("--repository").AppendQuoted(MakeAbsolute(Directory(".")).FullPath)
                .Append("--references").AppendQuoted(references.FullPath)
                .Append("--round").Append(round.ToString(CultureInfo.InvariantCulture))
                .Append("--warm-up").Append(warmUp.ToString(CultureInfo.InvariantCulture))
                .Append("--runs").Append(runs.ToString(CultureInfo.InvariantCulture))
                .Append("--output").AppendQuoted(results.CombineWithFilePath($"round-{round}.tsv").FullPath);

            foreach (var side in sideFiles)
            {
                arguments.Append("--side").AppendQuoted(
                    $"{side.Name}={sides.Combine(side.Name).CombineWithFilePath("SodaFlow.Analyzers.dll").FullPath}");
            }

            Information("Round {0} of {1}.", round, rounds);

            var measured = StartProcess(
                "dotnet",
                new ProcessSettings
                {
                    Arguments = arguments,
                    EnvironmentVariables = new Dictionary<string, string> { ["DOTNET_TieredPGO"] = "0" },
                });

            if (measured != 0)
            {
                throw new Exception($"Round {round} of the analyzer timing failed (exit {measured}).");
            }
        }
    }
    finally
    {
        RemoveBaselineTree(baselineTree);
    }
});

// The folder of --jobs has one folder for each job, with the round files that Measure-Analyzer
// wrote in that job.
Task("Compare-Analyzer")
    .Description("Decides on the results of each job in --jobs=<folder>, as Time-Analyzer does for one.")
    .Does(() =>
{
    var jobs = GetSubDirectories(MakeAbsolute(Directory(Argument<string>("jobs"))))
        .OrderBy(job => job.FullPath, StringComparer.Ordinal)
        .ToArray();

    if (jobs.Length == 0)
    {
        throw new Exception("The folder of --jobs has no folder of a job.");
    }

    CompareAnalyzerTiming(jobs: jobs);
});

// Runs the command "compare" of the timing app over the results of each job, and writes
// analyzer-timing/summary.md.
void CompareAnalyzerTiming(IReadOnlyCollection<DirectoryPath> jobs)
{
    var thresholdPercent = Argument("threshold-percent", 5.0);
    var floorMilliseconds = Argument("floor-ms", 0.25);

    DotNetBuild(timingProject.Path.FullPath, new DotNetBuildSettings { Configuration = configuration });

    var root = MakeAbsolute(timingDirectory);
    EnsureDirectoryExists(root);

    var tool = MakeAbsolute(File($"./src/Analyzers/SodaFlow.Analyzers.Timing/bin/{configuration}/net10.0/SodaFlow.Analyzers.Timing.dll"));
    var arguments = new ProcessArgumentBuilder()
        .AppendQuoted(tool.FullPath)
        .Append("compare")
        .Append("--threshold-percent").Append(thresholdPercent.ToString(CultureInfo.InvariantCulture))
        .Append("--floor-ms").Append(floorMilliseconds.ToString(CultureInfo.InvariantCulture))
        .Append("--summary").AppendQuoted(root.CombineWithFilePath("summary.md").FullPath);

    foreach (var job in jobs)
    {
        arguments.Append("--results").AppendQuoted(job.FullPath);
    }

    var compared = StartProcess("dotnet", new ProcessSettings { Arguments = arguments });

    if (compared != 0)
    {
        throw new Exception(
            "The loop analyzer of this tree is slower than that of the baseline, or the run was too "
            + "noisy to decide. The table above says which. A noisy run can be run again.");
    }
}

// A worktree of an earlier run that stopped before its end is still registered with git. Thus, the
// target removes it with git and not only from the disk.
void RemoveBaselineTree(DirectoryPath tree)
{
    if (DirectoryExists(tree))
    {
        Git($"worktree remove --force \"{tree.FullPath}\"");
    }

    Git("worktree prune");
}

void Git(string arguments)
{
    var exitCode = StartProcess("git", new ProcessSettings { Arguments = arguments });
    if (exitCode != 0)
    {
        throw new Exception($"git {arguments} failed (exit {exitCode}).");
    }
}

// compiler(line): RuleId: text - the shape a compiler error takes, because it is the shape an
// editor, a log reader and a person all already know how to scan.
string Describe(IIssue issue) =>
    $"{issue.AffectedFileRelativePath?.FullPath ?? "<solution>"}"
    + $"({issue.Line?.ToString() ?? "-"}): {issue.RuleId}: {issue.MessageText}";

// A dependency of Build rather than a step of its own in the workflow. As a dependency it runs
// everywhere without being listed anywhere - a local `dotnet cake` and CI both reach it through
// Build - so there is no list of steps for it to quietly fall off.
//
// It needs nothing compiled, so as a dependency of Build it still runs before anything is built
// and costs milliseconds.
Task("Verify-Inspection-Settings")
    .Description("Checks that every solution's inspection settings match the canonical ones.")
    .Does(() =>
{
    var canonicalPath = MakeAbsolute(inspectionSettings.Path).FullPath;
    var expected = System.IO.File.ReadAllBytes(canonicalPath);
    var problems = new List<string>();

    foreach (var mirrored in mirroredInspectionSettings)
    {
        var path = MakeAbsolute(mirrored.Path).FullPath;

        if (!System.IO.File.Exists(path))
        {
            problems.Add($"{mirrored.Path} is missing.");
            continue;
        }

        if (!System.IO.File.ReadAllBytes(path).SequenceEqual(expected))
        {
            problems.Add($"{mirrored.Path} differs from {inspectionSettings.Path}.");
        }
    }

    foreach (var problem in problems)
    {
        Error("  {0}", problem);
    }

    if (problems.Count > 0)
    {
        throw new Exception(
            $"{problems.Count} inspection settings file(s) out of step with {inspectionSettings.Path}, "
            + "listed above. Copy that file over them - they are meant to be byte-identical.");
    }

    Information(
        "All {0} mirrored inspection settings match {1}.",
        mirroredInspectionSettings.Length,
        inspectionSettings.Path);
});

// EnableDefaultItems is false in each Directory.Build.props, thus a source file is built only when
// an item names it. A library file that no item names usually breaks the build, because other code
// uses it. A test file that no item names does not: its tests do not run, and the build, the tests,
// and the inspection all pass. This target finds that file.
//
// It reads the files that git tracks, and not the disk, so that a scratch file that is not added
// does not stop a local build. It reads the Include of each item in each tracked project, props, and
// targets file, and needs nothing compiled. An Include with an MSBuild property in it is skipped: no
// source item has one, and those that have one name built outputs.
Task("Verify-Compile-Items")
    .Description("Checks that an item names each tracked source file under src and samples.")
    .Does(() =>
{
    var exitCode = StartProcess(
        "git",
        new ProcessSettings
        {
            Arguments = "-c core.quotepath=off ls-files -- src samples",
            RedirectStandardOutput = true,
        },
        out IEnumerable<string> output);

    if (exitCode != 0)
    {
        throw new Exception($"git ls-files exited with {exitCode}.");
    }

    var root = MakeAbsolute(Directory(".")).FullPath;
    var tracked = output.Where(path => path.Length > 0).ToList();
    var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var projectExtensions = new[] { ".csproj", ".fsproj", ".props", ".targets" };

    foreach (var project in tracked.Where(path =>
                 projectExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)))
    {
        var projectPath = System.IO.Path.Combine(root, project);
        var directory = System.IO.Path.GetDirectoryName(projectPath);

        foreach (var include in XDocument.Load(projectPath).Descendants().Select(element => element.Attribute("Include")?.Value))
        {
            foreach (var part in (include ?? string.Empty).Split(';'))
            {
                var itemPath = part.Trim().Replace('\\', System.IO.Path.DirectorySeparatorChar);

                if (itemPath.Length > 0 && !itemPath.Contains("$("))
                {
                    named.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, itemPath)));
                }
            }
        }
    }

    var sourceExtensions = new[] { ".cs", ".fs", ".fsi", ".xaml", ".axaml" };

    var sources = tracked
        .Where(path => sourceExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
        .ToList();

    var unnamed = sources
        .Where(path => !named.Contains(System.IO.Path.GetFullPath(System.IO.Path.Combine(root, path))))
        .ToList();

    foreach (var path in unnamed)
    {
        Error("  {0}", path);
    }

    if (unnamed.Count > 0)
    {
        throw new Exception(
            $"{unnamed.Count} tracked source file(s) that no project item names, listed above. "
            + "Default items are off, so each one is not built: add a Compile, Page, or AvaloniaXaml item "
            + "for it to its project, or remove it.");
    }

    Information("An item names each of the {0} tracked source files under src and samples.", sources.Count);
});

// Fantomas formats the F#. It uses the settings in the F# section of .editorconfig, at the version
// that .config/dotnet-tools.json pins. Both targets read the files that git tracks, as
// Verify-Compile-Items does. Thus, a scratch file that is not added does not stop a local build, and
// nothing under bin or obj is read.
//
// Build depends on this check and on the two checks above it. Thus, the build job of CI fails on F#
// that is not in the format of Fantomas. Format-FSharp is the fix: run it and commit what it changes.
List<string> TrackedFSharpFiles() =>
    GitLines(
            new ProcessArgumentBuilder()
                .Append("-c")
                .Append("core.quotepath=off")
                .Append("ls-files")
                .Append("--")
                .AppendQuoted("*.fs")
                .AppendQuoted("*.fsi")
                .AppendQuoted("*.fsx"),
            exitCodes: new[] { 0 })
        .Where(path => path.Length > 0)
        .ToList();

// Fantomas ends with 0 when it has nothing to change. With --check, it ends with 99 when it finds a
// file to change. It ends with 1 when it cannot read a file.
int RunFantomas(IReadOnlyList<string> files, bool check)
{
    var arguments = new ProcessArgumentBuilder().Append("fantomas");

    if (check)
    {
        arguments.Append("--check");
    }

    foreach (var file in files)
    {
        arguments.AppendQuoted(file);
    }

    return StartProcess("dotnet", new ProcessSettings { Arguments = arguments });
}

Task("Format-FSharp")
    .Description("Formats each tracked F# file with Fantomas.")
    .Does(() =>
{
    var files = TrackedFSharpFiles();
    var exitCode = RunFantomas(files, check: false);

    if (exitCode != 0)
    {
        throw new Exception($"Fantomas failed (exit {exitCode}).");
    }

    Information("Fantomas formatted the {0} tracked F# files.", files.Count);
});

Task("Verify-FSharp-Format")
    .Description("Checks that Fantomas would change no tracked F# file.")
    .Does(() =>
{
    var files = TrackedFSharpFiles();
    var exitCode = RunFantomas(files, check: true);

    if (exitCode == 99)
    {
        throw new Exception(
            "Fantomas would change the F# file(s) listed above. "
            + "Run dotnet cake --target=Format-FSharp and commit what it changes.");
    }

    if (exitCode != 0)
    {
        throw new Exception($"Fantomas failed (exit {exitCode}).");
    }

    Information("Fantomas would change none of the {0} tracked F# files.", files.Count);
});

// The whole of an inspection run, shared by the solution under src and by each sample. Extracted
// rather than duplicated because the reporting is the interesting part - the zero threshold, the
// listing before the throw - and two copies of that would drift.
//
// One report, at every severity, and it is both what fails the build and what the workflows hand to
// code scanning. Hints fail it too. inspectcode's default threshold is SUGGESTION, which reads like
// everything it has to say and is not: below it are hints - ReSharper's own, and the .NET analyzers',
// which inspectcode files as hints - and those are exactly what Rider shows while a suggestion-level
// gate never sees them. A finding nothing makes anyone act on is one the editor and CI disagree about.
void RunInspection(FilePath solutionPath, FilePath reportPath, string description)
{
    VerifyInspectedFileSizes(solutionPath);

    // The cache for the settings in force. inspectcode creates a cache directory itself, but only
    // after deciding it is usable; making it first keeps a first run on a clean tree from differing
    // from every run after it.
    var cacheDirectory = InspectionCacheFor();

    InvokeInspectCode(solutionPath, reportPath, cacheDirectory);

    var issues = ReadIssues(
            SarifIssuesFromFilePath(reportPath),
            Context.Environment.WorkingDirectory)
        .OrderBy(i => i.AffectedFileRelativePath?.FullPath ?? string.Empty, StringComparer.Ordinal)
        .ThenBy(i => i.Line ?? 0)
        .ToList();

    // Listed before the throw below, not after, because a build that fails on the inspection is
    // exactly the build that needs to say what the inspection found. This log is the whole of the
    // reporting done here; the SARIF it was read from is handed to code scanning by the workflow,
    // which puts the findings on the lines they are about.
    //
    // There used to be a second copy of this, pushed to AppVeyor's messages tab through Cake's own
    // AppVeyor provider. Worth recording why it was that and not Cake.Issues.PullRequests.AppVeyor,
    // in case anyone reaches for the equivalent again: that addin has no release built against Cake
    // 6, and under Cake 6 it dies with MissingMethodException on
    // Spectre.Console.Text..ctor(String, Style) as soon as it formats anything. Keeping it would
    // have meant holding the entire build at Cake 5 to satisfy one package.
    Information("InspectCode found {0} issue(s) in {1}.", issues.Count, description);
    foreach (var issue in issues)
    {
        Information("  {0}", Describe(issue));
    }

    // Anything at all fails the build, hints included. The threshold is zero rather than a count
    // because a count is a number that only ever goes up: it has to be raised to land the change that
    // raised it, and raising it is easier than fixing the thing.
    //
    // The way to make an inspection stop failing the build, other than fixing it, is to turn the
    // rule off or lower it in src/SodaFlow.sln.DotSettings, where Rider will then agree with CI.
    // Silencing something here would put CI and the editor into disagreement, which is the problem
    // this whole task exists to avoid.
    if (issues.Count > 0)
    {
        throw new Exception(
            $"InspectCode found {issues.Count} issue(s) in {description}, listed above. Fix them, or "
            + "change the rule in src/SodaFlow.sln.DotSettings.");
    }
}

// The cache directory for the settings in force: a subdirectory of inspectionCacheDirectory named by
// a hash of every file that decides what an inspection reports - the rule set, and the .editorconfig
// files, which carry code style too. A settings change therefore starts cold instead of reusing
// analysis made under the old settings. Any sibling left by other settings is removed on the way, so
// a cache carried between CI runs does not keep every version of the rule set it has ever seen, and
// anything at the top level from before caches were keyed goes with them.
//
// build.yml hashes the same files into its cache key. If it did not, a change to one of them would
// hit that key exactly, restore a cache built under the old settings, and never save the cold cache
// that replaced it - so every run after would start cold again.
DirectoryPath InspectionCacheFor()
{
    var inputs = new List<FilePath> { inspectionSettings.Path };
    inputs.AddRange(GetFiles("./.editorconfig"));
    inputs.AddRange(GetFiles("./src/**/.editorconfig"));
    inputs.AddRange(GetFiles("./samples/**/.editorconfig"));

    var root = MakeAbsolute(Directory("."));
    var ordered = inputs
        .Select(input => MakeAbsolute(input))
        .GroupBy(input => input.FullPath, StringComparer.Ordinal)
        .Select(group => group.First())
        .OrderBy(input => input.FullPath, StringComparer.Ordinal)
        .ToList();

    string key;
    using (var sha = System.Security.Cryptography.SHA256.Create())
    {
        foreach (var input in ordered)
        {
            // The path goes in as well as the content, so moving a file is a change too.
            var name = System.Text.Encoding.UTF8.GetBytes(root.GetRelativePath(input).FullPath + "\n");
            sha.TransformBlock(name, 0, name.Length, null, 0);

            var content = System.IO.File.ReadAllBytes(input.FullPath);
            sha.TransformBlock(content, 0, content.Length, null, 0);
        }

        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        key = BitConverter.ToString(sha.Hash, 0, 8).Replace("-", string.Empty).ToLowerInvariant();
    }

    EnsureDirectoryExists(inspectionCacheDirectory);

    foreach (var other in GetDirectories("./.inspectcode-cache/*"))
    {
        if (!string.Equals(other.GetDirectoryName(), key, StringComparison.Ordinal))
        {
            DeleteDirectory(other, new DeleteDirectorySettings { Recursive = true, Force = true });
        }
    }

    foreach (var loose in GetFiles("./.inspectcode-cache/*"))
    {
        DeleteFile(loose);
    }

    var current = inspectionCacheDirectory + Directory(key);
    EnsureDirectoryExists(current);

    Information(
        "Inspection cache {0}, keyed by {1}.",
        key,
        string.Join(", ", ordered.Select(input => root.GetRelativePath(input).FullPath)));

    return current;
}

Task("Verify-Inspected-File-Sizes")
    .Description("Checks that inspectcode can analyze the use of each compiled source file.")
    .Does(() => VerifyInspectedFileSizes(solution));

// Fails when a C# or F# file that a project of the solution compiles is larger than
// InspectedFileSizeLimit, and is not in largeFilesThatTheInspectionMayLeaveOut. Above the limit,
// inspectcode leaves the file out of the usage analysis with no message, and the report is then
// wrong for the other files. The fix is to split the file, by type or by partial class. The check
// reads the files that git tracks under the folder of the solution, and the Compile items of the
// projects there.
void VerifyInspectedFileSizes(FilePath solutionPath)
{
    var root = MakeAbsolute(Directory(".")).FullPath;
    var folder = System.IO.Path.GetRelativePath(root, MakeAbsolute(solutionPath).GetDirectory().FullPath);

    var tracked = GitLines(
            new ProcessArgumentBuilder()
                .Append("-c")
                .Append("core.quotepath=off")
                .Append("ls-files")
                .Append("--")
                .AppendQuoted(folder),
            exitCodes: new[] { 0 })
        .Where(path => path.Length > 0)
        .ToList();

    var compiled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    foreach (var project in tracked.Where(path =>
                 path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                 || path.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)))
    {
        var projectPath = System.IO.Path.Combine(root, project);
        var directory = System.IO.Path.GetDirectoryName(projectPath);

        foreach (var include in XDocument.Load(projectPath)
                     .Descendants()
                     .Where(element => element.Name.LocalName == "Compile")
                     .Select(element => element.Attribute("Include")?.Value ?? string.Empty))
        {
            foreach (var part in include
                         .Split(';')
                         .Select(part => part.Trim())
                         .Where(part => part.Length > 0 && !part.Contains("$(")))
            {
                compiled.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, part.Replace('\\', '/'))));
            }
        }
    }

    var sourceExtensions = new[] { ".cs", ".fs", ".fsi" };
    var tooLarge = new List<string>();

    foreach (var path in tracked.Where(path =>
                 sourceExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)))
    {
        var fullPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, path));
        var size = new System.IO.FileInfo(fullPath).Length;

        if (size <= InspectedFileSizeLimit || !compiled.Contains(fullPath))
        {
            continue;
        }

        if (largeFilesThatTheInspectionMayLeaveOut.TryGetValue(path, out var reason))
        {
            Information(
                "{0} has {1:N0} bytes, more than {2:N0}. It can, because {3}",
                path,
                size,
                InspectedFileSizeLimit,
                reason);
            continue;
        }

        tooLarge.Add($"{path}: {size:N0} bytes");
    }

    foreach (var line in tooLarge)
    {
        Error("  {0}", line);
    }

    if (tooLarge.Count > 0)
    {
        throw new Exception(
            $"{tooLarge.Count} compiled source file(s) above {InspectedFileSizeLimit:N0} bytes, listed above. Above "
            + "that size, inspectcode leaves a file out of the usage analysis with no message: a member that only "
            + "the file uses is reported as never used, and nothing in the file is reported as unused. Split the "
            + "file, by type or by partial class. See InspectedFileSizeLimit.");
    }
}

// One inspectcode run over one solution, writing SARIF at every severity.
void InvokeInspectCode(FilePath solutionPath, FilePath outputPath, DirectoryPath cacheDirectory)
{
    // inspectcode comes from the jetbrains.resharper.globaltools local tool, pinned alongside Cake
    // in .config/dotnet-tools.json, so the agent inspects with the version a developer does. There
    // is no Cake alias for it; a process call is the whole of the integration.
    var arguments = new ProcessArgumentBuilder()
        .Append("jb")
        .Append("inspectcode")
        .AppendQuoted(MakeAbsolute(solutionPath).FullPath)
        .AppendSwitchQuoted("--output", "=", MakeAbsolute(outputPath).FullPath)
        .Append("--format=Sarif")
        // The same settings Rider applies, named explicitly rather than left to inspectcode's
        // lookup: that lookup pairs a .DotSettings file with a solution of the same name, and the
        // solutions here are .slnx while the settings are .sln.DotSettings.
        //
        // Absolute, and that is load-bearing rather than tidy: inspectcode ignores a relative
        // --settings path without saying so, and inspects with its own defaults instead.
        .AppendSwitchQuoted("--settings", "=", MakeAbsolute(inspectionSettings.Path).FullPath)
        // See the declaration of inspectionCacheDirectory for what a cache buys, and
        // InspectionCacheFor for when reusing one is safe. It is given here rather than left to
        // inspectcode's own temporary location so that CI can carry it between runs and a developer
        // keeps one between invocations.
        .AppendSwitchQuoted("--caches-home", "=", MakeAbsolute(cacheDirectory).FullPath)
        // Absolute paths in the SARIF, which is what lets the issues be reported against paths from
        // the repository root. Left relative, they come out relative to the solution directory -
        // CSharp/SodaFlow/Foo.cs for a file that lives at src/CSharp/SodaFlow/Foo.cs - because the
        // reader takes the URI as written rather than rebasing it.
        .Append("--absolute-paths")
        // Already built by whatever depends on this. Building it again would double the cost of the
        // phase for no gain, so tell inspectcode which configuration it is looking at instead of
        // letting it pick one and build it.
        .Append("--no-build")
        .Append($"--properties:Configuration={configuration}")
        // Every severity inspectcode has. Its default is SUGGESTION, which leaves hints out. INFO
        // rather than HINT, so that no tier below hints can be left out without someone deciding to.
        .Append("--severity=INFO")
        .Append("--verbosity=WARN");

    // Two filters, because the handlers of the two streams can run at the same time.
    var outputFilter = new WatcherTimeoutFilter(Console.Out.WriteLine);
    var errorFilter = new WatcherTimeoutFilter(Console.Error.WriteLine);

    var exitCode = StartProcess(
        "dotnet",
        new ProcessSettings
        {
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectedStandardOutputHandler = line =>
            {
                outputFilter.Add(line);
                return line;
            },
            RedirectStandardError = true,
            RedirectedStandardErrorHandler = line =>
            {
                errorFilter.Add(line);
                return line;
            },
        });

    outputFilter.Complete();
    errorFilter.Complete();

    var leftOut = outputFilter.Count + errorFilter.Count;
    if (leftOut > 0)
    {
        Information(
            "Left out {0} errors of inspectcode about file watchers that it did not close in time.",
            leftOut);
    }

    if (exitCode != 0)
    {
        throw new Exception($"inspectcode failed (exit {exitCode}).");
    }
}

// inspectcode watches the folders of the packages, and logs an error with a stack trace for each
// watcher that does not close in 15 seconds. One run logged 101 of them, which was 1,728 of the
// 2,770 lines of the job. This class leaves those blocks out and counts them.
//
// Only a block with exactly that form is left out. For a line that does not fit, the lines held
// back are written too, thus each other error of inspectcode stays in the log.
class WatcherTimeoutFilter
{
    private const string Start = "Cannot dispose FileSystemWatcher for directory '";
    private const string End = " seconds timeout";
    private const int LongestBlock = 60;

    private readonly Action<string> write;
    private readonly List<string> held = new List<string>();
    private bool blockEnded;

    public WatcherTimeoutFilter(Action<string> write)
    {
        this.write = write;
    }

    public int Count { get; private set; }

    public void Add(string line)
    {
        if (line == null)
        {
            return;
        }

        // The empty line after a block belongs to the block.
        var isAfterBlock = this.blockEnded;
        this.blockEnded = false;
        if (isAfterBlock && line.Length == 0)
        {
            return;
        }

        if (this.held.Count > 0 && !this.Continues(line))
        {
            this.Complete();
        }

        if (this.held.Count == 0 && !IsStart(line))
        {
            this.write(line);
            return;
        }

        this.held.Add(line);

        if (this.held.Count > 4 && line.StartsWith("HResult = ", StringComparison.Ordinal))
        {
            this.held.Clear();
            this.blockEnded = true;
            this.Count++;
        }
    }

    // Writes the lines of a block that did not end.
    public void Complete()
    {
        foreach (var line in this.held)
        {
            this.write(line);
        }

        this.held.Clear();
    }

    private static bool IsStart(string line) =>
        line.StartsWith(Start, StringComparison.Ordinal) && line.EndsWith(End, StringComparison.Ordinal);

    private bool Continues(string line) =>
        this.held.Count switch
        {
            1 => line.Length == 0,
            2 => line == "--- EXCEPTION #1/1 [LoggerException]",
            3 => line == $"Message = \"{this.held[0]}\"",
            _ => this.held.Count < LongestBlock
                && !IsStart(line)
                && !line.StartsWith("--- EXCEPTION", StringComparison.Ordinal),
        };
}

Task("Inspect-Code")
    .Description("Runs JetBrains InspectCode over the solution and reports what it finds.")
    .IsDependentOn("Build")
    .Does(() =>
{
    CleanDirectory(inspectionDirectory);

    RunInspection(
        solution.Path,
        (inspectionDirectory + File("inspectcode.sarif")).Path,
        solution.Path.FullPath);
});

// One sample per run, named by --sample, because that is the shape of the samples workflow: a job
// per sample, so a failure says which sample rather than only which repository.
//
// Not dependent on Build, which compiles the solution under src. A sample does not use it - the
// samples reference published packages - and the workflow has already built the sample itself by
// the time this runs.
Task("Inspect-Sample")
    .Description("Runs JetBrains InspectCode over one sample solution. Pass --sample=Counter.")
    .Does(() =>
{
    if (string.IsNullOrWhiteSpace(sampleName))
    {
        throw new Exception("Pass which sample to inspect, for example --sample=Counter.");
    }

    var sampleSolution = File($"./samples/{sampleName}/SodaFlow.Samples.{sampleName}.slnx");

    if (!FileExists(sampleSolution))
    {
        throw new Exception($"No sample solution at {sampleSolution.Path}.");
    }

    // Not cleaned, unlike the inspection above: each sample writes its own report, and running every
    // sample locally should end with a report for each rather than only the last.
    EnsureDirectoryExists(inspectionDirectory);

    RunInspection(
        sampleSolution.Path,
        (inspectionDirectory + File($"inspectcode-{sampleName}.sarif")).Path,
        $"the {sampleName} sample");
});

// The package of each MinVerTagPrefix under src, with its project. Read from the projects, where
// MinVerTagPrefix and PackageId already live, rather than kept as a second copy here that could
// drift from them - which has happened before, in a comment. Verify-Release-Order,
// Verify-Published-Dependencies, and Publish all read this one map, thus they cannot disagree about
// the package of a tag.
//
// A project with a MinVerTagPrefix and no PackageId is not a package, and is not in the map. The
// analyzer and its code fixes are such projects: they ship inside SodaFlow and take its prefix,
// sodaflow-, thus a sodaflow- tag names the SodaFlow package.
Dictionary<string, (string Id, FilePath Project)> PackagesByPrefix()
{
    var packages = new Dictionary<string, (string Id, FilePath Project)>(StringComparer.Ordinal);
    foreach (var project in GetFiles("./src/**/*.csproj") + GetFiles("./src/**/*.fsproj"))
    {
        var document = XDocument.Load(project.FullPath);
        var prefix = document.Descendants("MinVerTagPrefix").FirstOrDefault();
        var id = document.Descendants("PackageId").FirstOrDefault();
        if (prefix != null && id != null)
        {
            packages[prefix.Value] = (id.Value, project);
        }
    }

    if (packages.Count == 0)
    {
        throw new Exception("Found no project under src declaring both MinVerTagPrefix and PackageId.");
    }

    return packages;
}

// The prefixes that a tag starts with. The rest of the tag is the version, thus it must start with a
// digit. Otherwise sodaflow- would claim sodaflow-core-3.0.0.
List<string> PrefixesOf(string tag, IEnumerable<string> prefixes) =>
    prefixes
        .Where(p => IsTagOf(tag, p))
        .OrderBy(p => p, StringComparer.Ordinal)
        .ToList();

bool IsTagOf(string tag, string prefix) =>
    tag.StartsWith(prefix, StringComparison.Ordinal) && tag.Length > prefix.Length && char.IsDigit(tag[prefix.Length]);

// The one package that a tag releases. It throws for a tag that names no package, and for a tag that
// names more than one. A tag build that releases nothing and stays green is the failure that is
// hardest to see. A tag build that publishes the wrong package cannot be undone, because nuget.org
// does not let a version be deleted or used again, only unlisted.
//
// More than one match needs one prefix that extends another with a digit, which no prefix here does.
// If a prefix that is added later does that, the tag build fails until somebody renames one of them.
// Picking one would be a guess.
//
// The likely way to name no package is a tag with an old prefix, or with a typing error. The message
// lists the prefixes that the projects declare now.
(string Id, FilePath Project) PackageOfTag(string tag, Dictionary<string, (string Id, FilePath Project)> packages)
{
    var prefixes = PrefixesOf(tag, packages.Keys);

    if (prefixes.Count == 0)
    {
        throw new Exception(
            $"Tag '{tag}' does not name a package in this repository, so this build would release " +
            "nothing. A release tag is the MinVerTagPrefix of a project under src followed by its version. " +
            "The prefixes are: " +
            string.Join(", ", packages.Keys.OrderBy(p => p, StringComparer.Ordinal)) + ". " +
            "Delete the tag, and push one with the prefix of the package.");
    }

    if (prefixes.Count > 1)
    {
        throw new Exception(
            $"Tag '{tag}' matches more than one package prefix: {string.Join(", ", prefixes)}. " +
            "Rename one of them so that neither extends the other.");
    }

    // MinVer does not read a version that is not SemVer 2.0.0. It then gives the package the version of
    // an earlier tag, and a push of that package publishes a version that this tag does not name.
    var version = tag.Substring(prefixes[0].Length);
    if (!IsSemVer(version))
    {
        throw new Exception(
            $"Tag '{tag}' names the version '{version}', which is not a SemVer 2.0.0 version such as 6.0.1 " +
            "or 6.1.0-rc.1. MinVer does not read such a tag, so this build would give the package the " +
            "version of an earlier tag. Delete the tag, and push one with a SemVer version.");
    }

    return packages[prefixes[0]];
}

// Throws when the package in artifacts does not have the version that the tag names. MinVer gives a
// package the highest version of the tags on its commit. Thus, a second tag of the package on the commit
// of this tag gives a package that this tag does not name. Publish calls this before the push, because
// a version that is on nuget.org stays there.
void VerifyPackageHasVersionOfTag(string tag, IEnumerable<string> prefixes, string packageId, FilePath package)
{
    var tagVersion = tag.Substring(PrefixesOf(tag, prefixes).Single().Length);
    var packageVersion = NuspecValue(NuspecOf(package), "version");
    if (tagVersion != packageVersion)
    {
        throw new Exception(
            $"Tag '{tag}' names version {tagVersion}, and the {packageId} package in artifacts has version " +
            $"{packageVersion}.");
    }
}

// Throws when the first line of the release notes of a package is not the version of the tag, without its prerelease
// label and its build metadata.
void VerifyNotesStartWithVersionOfTag(string tag, IEnumerable<string> prefixes, string packageId, FilePath project)
{
    var tagVersion = tag.Substring(PrefixesOf(tag, prefixes).Single().Length);
    var expected = tagVersion.Split('-', '+')[0];
    var newest = NewestNotesVersionOf(project);
    if (newest != expected)
    {
        var notes = Context.Environment.WorkingDirectory.GetRelativePath(NotesFileOf(project));
        throw new Exception(
            $"Tag '{tag}' releases {packageId} {tagVersion}, and {notes} starts with the section {newest}. The " +
            $"package would get the notes of {newest}. Start a section {expected} at the top of that file in a pull " +
            "request, and tag the commit that has it." +
            (IsPrerelease(tagVersion) ? $" Each prerelease of {expected} uses that one section." : string.Empty));
    }
}

// The projects that a project file names in a ProjectReference, for a .csproj and an .fsproj alike.
// The reference to the analyzer that src/Directory.Build.targets gives each C# project is not in the
// project file, and a package does not depend on it. A reference with ReferenceOutputAssembly="false",
// such as the one from SodaFlow to the code fixes, is in the list. The walk goes through it, but such a
// project is not a package, thus the check finds nothing to release there.
List<FilePath> ProjectReferencesOf(FilePath project) =>
    XDocument.Load(project.FullPath)
        .Descendants("ProjectReference")
        .Select(reference => reference.Attribute("Include")?.Value)
        .Where(include => !string.IsNullOrEmpty(include))
        .Select(include => new FilePath(System.IO.Path.GetFullPath(
            System.IO.Path.Combine(project.GetDirectory().FullPath, include.Replace('\\', '/')))))
        .ToList();

// The lines that a git command writes. It throws when git ends with a code that is not in exitCodes.
List<string> GitLines(ProcessArgumentBuilder arguments, int[] exitCodes)
{
    var exitCode = StartProcess(
        "git",
        new ProcessSettings { Arguments = arguments, RedirectStandardOutput = true },
        out var lines);

    if (!exitCodes.Contains(exitCode))
    {
        throw new Exception($"git {arguments.Render()} failed with exit code {exitCode}.");
    }

    return lines.ToList();
}

// The last tag of a package: the tag that MinVer takes the version of the package from at a commit. The
// commit is this one, or the one that the caller gives.
//
// This function goes through the history as MinVer 8.0.0 does in Versioner.GetCandidates. It goes back
// from the commit through each parent, and stops on each path at the first commit that has a tag of the
// package. The last tag is the highest version of the tags on those commits. It is not always the highest
// tag of the history. If each path gets to the tag of a lower version before the tag of a higher one,
// MinVer gives the lower version to the package, and this function gives that tag. A different result
// here makes the check compare the package with a tag that the build does not use.
//
// A tag of the package is one that MinVer reads as such: the prefix, and then a SemVer 2.0.0 version.
// MinVer ignores the case of the letters in the prefix.
//
// The order is that of CompareSemVer, and not that of git. With --sort=-v:refname, git puts
// 4.1.0-rc.1 before 4.1.0, and the check then compares a package with its release candidate. For two
// tags with the same version, MinVer takes the one that it finds first, and OrderByDescending keeps
// that order.
string LastTag(string prefix, string commit = "HEAD")
{
    static string TagOf(string reference)
    {
        var tag = reference.Substring("refs/tags/".Length);
        return tag.EndsWith("^{}", StringComparison.Ordinal) ? tag.Substring(0, tag.Length - "^{}".Length) : tag;
    }

    // Each line is a commit and then its parents. The first line is the commit to start from.
    var history = GitLines(
            new ProcessArgumentBuilder().Append("rev-list").Append("--parents").Append(commit),
            exitCodes: new[] { 0 })
        .Select(line => line.Split(' '))
        .ToList();
    var parentsOf = history.ToDictionary(shas => shas[0], shas => shas.Skip(1).ToList(), StringComparer.Ordinal);

    // Each line is an object and then a tag that names it. An annotated tag has two lines. The first line
    // has the tag object, which is not in the history. The second line has the commit, and ^{} after the
    // tag. git show-ref ends with 1 when the repository has no tag.
    var tagsOf = GitLines(
            new ProcessArgumentBuilder().Append("show-ref").Append("--tags").Append("--dereference"),
            exitCodes: new[] { 0, 1 })
        .Select(line => line.Split(' '))
        .Select(fields => (Sha: fields[0], Tag: TagOf(fields[1])))
        .Where(pair =>
            pair.Tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && IsSemVer(pair.Tag.Substring(prefix.Length)))
        .ToLookup(pair => pair.Sha, pair => pair.Tag, StringComparer.Ordinal);

    var nearest = new List<string>();
    var visited = new HashSet<string>(StringComparer.Ordinal);
    var next = new Stack<string>();
    next.Push(history[0][0]);
    while (next.Count > 0)
    {
        var current = next.Pop();
        if (!visited.Add(current))
        {
            continue;
        }

        if (tagsOf.Contains(current))
        {
            nearest.AddRange(tagsOf[current]);
            continue;
        }

        // The stack gives the first parent first, which is the order of MinVer.
        foreach (var parent in Enumerable.Reverse(parentsOf[current]))
        {
            next.Push(parent);
        }
    }

    return nearest
        .OrderByDescending(tag => tag.Substring(prefix.Length), Comparer<string>.Create(CompareSemVer))
        .FirstOrDefault();
}

// True for a version as SemVer 2.0.0 writes it: three numbers, an optional prerelease part, and
// optional build metadata. A number has no zero before it. This is the expression of semver.org, but it
// uses [0-9] and not \d, and \z and not $. In .NET, \d also matches the digits of other scripts, and $
// also matches before a newline at the end.
bool IsSemVer(string text) =>
    Regex.IsMatch(
        text,
        @"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)"
            + @"(?:-((?:0|[1-9][0-9]*|[0-9]*[a-zA-Z-][0-9a-zA-Z-]*)"
            + @"(?:\.(?:0|[1-9][0-9]*|[0-9]*[a-zA-Z-][0-9a-zA-Z-]*))*))?"
            + @"(?:\+([0-9a-zA-Z-]+(?:\.[0-9a-zA-Z-]+)*))?\z",
        RegexOptions.CultureInvariant);

// Compares two versions that IsSemVer accepts, in the order that SemVer 2.0.0 gives them. A version is
// after each of its prereleases: 4.1.0-0.1, 4.1.0-rc.1, 4.1.0-rc.2, 4.1.0, 4.10.0. Build metadata
// does not change the order.
int CompareSemVer(string left, string right)
{
    static string WithoutMetadata(string version) => version.Split('+')[0];

    static string[] NumbersOf(string version) => WithoutMetadata(version).Split('-')[0].Split('.');

    static string[] LabelsOf(string version)
    {
        var withoutMetadata = WithoutMetadata(version);
        return withoutMetadata.Contains('-')
            ? withoutMetadata.Substring(withoutMetadata.IndexOf('-') + 1).Split('.')
            : Array.Empty<string>();
    }

    static bool IsNumber(string label) => label.All(character => character >= '0' && character <= '9');

    // A number has no zero before it, thus the longer number is the larger one.
    static int CompareNumbers(string left, string right) =>
        left.Length != right.Length ? left.Length.CompareTo(right.Length) : string.CompareOrdinal(left, right);

    // A label that is a number is before a label that is not one. Two other labels are in ASCII order.
    static int CompareLabels(string left, string right) =>
        (IsNumber(left), IsNumber(right)) switch
        {
            (true, true) => CompareNumbers(left, right),
            (true, false) => -1,
            (false, true) => 1,
            _ => string.CompareOrdinal(left, right),
        };

    var numbers = NumbersOf(left).Zip(NumbersOf(right), CompareNumbers).FirstOrDefault(result => result != 0);
    if (numbers != 0)
    {
        return numbers;
    }

    // A version with no prerelease part is after each version with one.
    var leftLabels = LabelsOf(left);
    var rightLabels = LabelsOf(right);
    if (leftLabels.Length == 0 || rightLabels.Length == 0)
    {
        return (leftLabels.Length == 0 ? 1 : 0) - (rightLabels.Length == 0 ? 1 : 0);
    }

    // When each label of the shorter list is the same, the longer list is the higher version.
    var labels = leftLabels.Zip(rightLabels, CompareLabels).FirstOrDefault(result => result != 0);
    return labels != 0 ? labels : leftLabels.Length.CompareTo(rightLabels.Length);
}

// True when a folder is different at this commit and at a tag. A Markdown file does not count: the
// release notes and the readme of a package are in its folder, and a change to them does not change
// what the build compiles.
bool ChangedSince(string tag, DirectoryPath folder)
{
    // git diff --quiet gives 1 for a difference and 0 for none. A larger code is a failure of git.
    var exitCode = StartProcess(
        "git",
        new ProcessSettings
        {
            Arguments = new ProcessArgumentBuilder()
                .Append("diff").Append("--quiet").Append(tag).Append("HEAD")
                .Append("--")
                .AppendQuoted(folder.FullPath)
                .AppendQuoted($":(exclude,glob){folder.FullPath}/**/*.md"),
        });

    if (exitCode > 1)
    {
        throw new Exception($"git diff failed with exit code {exitCode}.");
    }

    return exitCode == 1;
}

// Each package of this repository that a project compiles against, directly or through a different
// project, and that changed after its last tag. The list puts a package after the packages that it
// compiles against, which is the order to release them in.
List<string> UnreleasedReferences(FilePath project, Dictionary<string, (string Id, FilePath Project)> packages)
{
    var prefixByProject = packages.ToDictionary(
        package => package.Value.Project.FullPath,
        package => package.Key,
        StringComparer.OrdinalIgnoreCase);
    var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var unreleased = new List<string>();

    void Visit(FilePath reference)
    {
        if (!visited.Add(reference.FullPath))
        {
            return;
        }

        foreach (var next in ProjectReferencesOf(reference))
        {
            Visit(next);
        }

        if (!prefixByProject.TryGetValue(reference.FullPath, out var prefix))
        {
            return;
        }

        var id = packages[prefix].Id;
        var folder = Context.Environment.WorkingDirectory.GetRelativePath(reference.GetDirectory());
        var lastTag = LastTag(prefix);
        if (lastTag == null)
        {
            unreleased.Add($"{id}: there is no tag {prefix}<version> in the history of this commit.");
        }
        else if (ChangedSince(lastTag, folder))
        {
            unreleased.Add($"{id}: {folder.FullPath} changed after {lastTag}.");
        }
    }

    foreach (var reference in ProjectReferencesOf(project))
    {
        Visit(reference);
    }

    return unreleased;
}

// A tag build packs all packages from the source at its commit. A package that the tagged package
// references declares the version of its last tag. But the build compiles the tagged package against
// the source of that package at this commit. If that source changed after its last tag, the release
// names a version of it that does not have what the build used. Nobody can replace a version after
// it is on nuget.org. Thus, a tag build runs this check before it builds, and the check names each
// package to release first.
//
// The check compares the folder of each project that the tagged project references, directly or
// through a different project, with the last tag of that project. It does not see a change that is
// not in those folders, for example in src/Directory.Build.props or src/Directory.Build.targets. A
// change there can change each package, and a person must decide which packages to release for it.
// The check also does not see a Markdown file in a folder. See ChangedSince.
//
// The check also fails when the release notes of the package do not start with the version of the tag. The pack takes
// the newest section of the notes, whatever its version is. Thus, without this check, the package gets the notes of the
// version before it. All prereleases of a version use the section of that version, because the pack and NextReleaseOf
// read a section line without a label only.
Task("Verify-Release-Order")
    .Description(
        "Fails when the tag names no package, when the release notes do not start with the version of the tag, or " +
        "when the tagged package compiles against a package here that changed after its last tag.")
    .Does(() =>
{
    // With --tag, the check runs for a tag before the push.
    var tag = ReleaseTag();
    if (string.IsNullOrEmpty(tag))
    {
        Information("Not a tag build, and no --tag was given - nothing to check.");
        return;
    }

    // Fails here, before the build and the tests, for a tag that names no package or more than one. This
    // failure skips the publish job, which would otherwise release nothing or the wrong package.
    var packages = PackagesByPrefix();
    var (packageId, project) = PackageOfTag(tag, packages);
    VerifyNotesStartWithVersionOfTag(tag, packages.Keys, packageId, project);

    var unreleased = UnreleasedReferences(project, packages);

    if (unreleased.Count > 0)
    {
        throw new Exception(
            $"Tag '{tag}' releases {packageId}, which compiles against packages of this repository that " +
            "changed after their last tag. Release them first, in this order:" + Environment.NewLine +
            string.Join(Environment.NewLine, unreleased.Select(entry => "  " + entry)) + Environment.NewLine +
            "Tag each one on this commit, and wait until nuget.org lists its version. Then run this build " +
            "again. The \"How to release\" section of CONTRIBUTING.md gives the steps.");
    }

    Information("Tag '{0}' releases {1}, and each package that it compiles against is released.", tag, packageId);
});

// Each project that a project references, directly or through a different project.
List<FilePath> ReferencedProjects(FilePath project)
{
    var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var references = new List<FilePath>();

    void Visit(FilePath from)
    {
        foreach (var reference in ProjectReferencesOf(from).Where(reference => visited.Add(reference.FullPath)))
        {
            references.Add(reference);
            Visit(reference);
        }
    }

    Visit(project);
    return references;
}

// The paths in the repository that the content of a package comes from. The first is the folder of its project. The
// others are outside that folder, and the project packs a file from each of them. For a file that a different project
// builds, the path is the folder of that project. The analyzer and its code fixes ship inside SodaFlow this way. No
// project reference in the project file of SodaFlow names the analyzer.
List<DirectoryPath> SourcesOf(FilePath project)
{
    static string BeforeBin(string path)
    {
        var bin = path.IndexOf("/bin/", StringComparison.OrdinalIgnoreCase);
        return bin < 0 ? path : path.Substring(0, bin);
    }

    string InRepository(string path) =>
        System.IO.Path.GetRelativePath(Context.Environment.WorkingDirectory.FullPath, path).Replace('\\', '/');

    var folder = project.GetDirectory().FullPath;
    var packedFromOutside = XDocument.Load(project.FullPath)
        .Descendants()
        .Where(item => string.Equals(item.Attribute("Pack")?.Value, "true", StringComparison.OrdinalIgnoreCase))
        .Select(item => item.Attribute("Include")?.Value)
        .Where(include => include != null && include.StartsWith("..", StringComparison.Ordinal))
        .Select(include => InRepository(System.IO.Path.Combine(folder, include.Replace('\\', '/'))))
        .Select(BeforeBin);

    return packedFromOutside
        .Prepend(InRepository(folder))
        .Distinct(StringComparer.Ordinal)
        .Select(path => new DirectoryPath(path))
        .ToList();
}

// Verify-Release-Order looks at the packages that a tagged package compiles against. Thus, it never names a package
// that no other package compiles against. A change to such a package can then stay unpublished after a release (G75).
// This target looks at each package. Run it before a release, to find the packages to tag. Run it again after the last
// tag, to make sure that none is left.
//
// A package is in the list when one of its sources changed after its last tag, with the rule of ChangedSince. It is
// also in the list when its notes start a version after that tag. That finds the stable release of a package whose last
// tag is a release candidate, where no source changed after the candidate.
//
// A package with no change of its own is in the list when a package that it references is in the list, or has a later
// release than the one that the last release of this package accepts as its lowest version. NuGet takes the lowest
// version of a range. Thus, a project that references only a wrapper gets the old core until the wrapper has a release
// too. A later prerelease counts only for a package that accepts a prerelease already, because a stable package cannot
// depend on one.
//
// The target only lists. A change that is not released yet is the usual state of main, and not a failure.
Task("List-Unreleased-Packages")
    .Description(
        "Lists each package that changed after its last tag, or that depends on such a package or on a later release, " +
        "in the order to release them in.")
    .Does(() =>
{
    var packages = PackagesByPrefix();
    var packageProjects = packages.Values
        .Select(package => package.Project.FullPath)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    // The two files that each project under src imports. A change to one can change each package or none.
    var sharedFiles = new[] { "src/Directory.Build.props", "src/Directory.Build.targets" };
    var changedSharedFiles = new HashSet<string>(StringComparer.Ordinal);
    var unreleased = new List<string>();
    var statusByProject = new Dictionary<string, ReleaseStatus>(StringComparer.OrdinalIgnoreCase);

    // A package references more packages than each package that it references. Thus, this puts a package after them.
    foreach (var (prefix, (id, project)) in packages
        .OrderBy(package =>
            ReferencedProjects(package.Value.Project).Count(project => packageProjects.Contains(project.FullPath)))
        .ThenBy(package => package.Value.Id, StringComparer.Ordinal))
    {
        var lastTag = LastTag(prefix);
        if (lastTag == null)
        {
            unreleased.Add($"{id}: there is no tag {prefix}<version> in the history of this commit.");
            continue;
        }

        var changedSources = SourcesOf(project)
            .Where(source => ChangedSince(lastTag, source))
            .Select(source => source.FullPath)
            .ToList();
        var tagVersion = lastTag.Substring(prefix.Length);
        var nextVersion = NextReleaseOf(project, tagVersion);
        var hasNewNotes = CompareSemVer(nextVersion, tagVersion) > 0;

        changedSharedFiles.UnionWith(GitLines(
            new ProcessArgumentBuilder()
                .Append("diff").Append("--name-only").Append(lastTag).Append("HEAD")
                .Append("--").Append(sharedFiles[0]).Append(sharedFiles[1]),
            exitCodes: new[] { 0 }));

        var newerDependencies = ReferencedProjects(project)
            .Where(reference => statusByProject.ContainsKey(reference.FullPath))
            .Select(reference => statusByProject[reference.FullPath])
            .Select(dependency => (
                Status: dependency,
                Accepted: LastTag(dependency.Prefix, lastTag)?.Substring(dependency.Prefix.Length)))
            .Where(dependency => dependency.Accepted != null && IsNewer(dependency.Status, dependency.Accepted))
            .ToList();
        var isListed = changedSources.Count > 0 || hasNewNotes || newerDependencies.Count > 0;
        statusByProject.Add(
            project.FullPath,
            new ReleaseStatus(
                Id: id,
                Prefix: prefix,
                Version: isListed ? nextVersion : tagVersion,
                IsListed: isListed));

        if (!isListed)
        {
            continue;
        }

        var newerNames = string.Join(", ", newerDependencies.Select(dependency => dependency.Status.Id));
        var reason = changedSources.Count > 0
            ? $"{string.Join(", ", changedSources)} changed after {lastTag}."
            : $"no source changed after {lastTag}, but " +
              (newerDependencies.Count > 0
                  ? $"{lastTag} does not bring in the newest version of {newerNames}."
                  : "the release notes start a later version.");

        // The range of the last release ends before the next major of the dependency. Thus, only a new major of this
        // package can accept that major.
        var newMajors = newerDependencies
            .Where(dependency => MajorOf(dependency.Status.Version) != MajorOf(dependency.Accepted))
            .Select(dependency => $"{dependency.Status.Id} {dependency.Status.Version}")
            .ToList();
        var next = newMajors.Count > 0 && MajorOf(nextVersion) == MajorOf(tagVersion)
            ? $"It needs its next major, because {lastTag} does not accept {string.Join(", ", newMajors)}. Start a " +
              "section for that major in the release notes before the tag."
            : hasNewNotes
                ? $"The next tag is {prefix}{nextVersion}."
                : $"The release notes have no section after {tagVersion}. Add one before the tag.";
        unreleased.Add($"{id}: {reason} {next}");
    }

    bool IsNewer(ReleaseStatus dependency, string accepted) =>
        dependency.IsListed ||
        CompareSemVer(dependency.Version, accepted) > 0 &&
        (!IsPrerelease(dependency.Version) || IsPrerelease(accepted));

    if (unreleased.Count == 0)
    {
        Information(
            "Each of the {0} packages is released: none changed after its last tag, and none depends on a package " +
            "with a later release.",
            packages.Count);
    }
    else
    {
        Information(
            "{0} of the {1} packages need a release. In the order to release them in:",
            unreleased.Count,
            packages.Count);
        foreach (var entry in unreleased)
        {
            Information("  {0}", entry);
        }
    }

    if (changedSharedFiles.Count > 0)
    {
        Warning(
            "{0} changed after the last tag of a package. Such a change can be in each package, and this list does " +
            "not count it. Decide by hand which packages it releases.",
            string.Join(" and ", changedSharedFiles.OrderBy(file => file, StringComparer.Ordinal)));
    }
});

// What List-Unreleased-Packages knows of a package: its version, which is that of its next release when the package is
// in the list, and that of its last tag otherwise.
sealed record ReleaseStatus(string Id, string Prefix, string Version, bool IsListed);

string MajorOf(string version) => version.Split('.')[0];

// True for the build of a tag in GitHub Actions, which is the one build that publishes.
bool IsTagBuild() =>
    BuildSystem.IsRunningOnGitHubActions &&
    GitHubActions.Environment.Workflow.RefType == GitHubActionsRefType.Tag;

// The tag that this run releases: --tag, or else the tag of a tag build. Empty for each other run. Thus,
// --tag runs the release tasks on a machine, for a rehearsal, with the tag that a push gives.
string ReleaseTag()
{
    var tag = Argument("tag", IsTagBuild() ? GitHubActions.Environment.Workflow.RefName : string.Empty);
    if (IsTagBuild() && string.IsNullOrEmpty(tag))
    {
        throw new Exception(
            "This is a tag build but the tag name is empty, so there is no way to tell which " +
            "package it releases.");
    }

    return tag;
}

// The feed as a URL, or null when it is a folder.
Uri FeedUrl() =>
    Uri.TryCreate(nugetSource, UriKind.Absolute, out var source) &&
    (source.Scheme == Uri.UriSchemeHttp || source.Scheme == Uri.UriSchemeHttps)
        ? source
        : null;

// The one package file of a package in artifacts.
FilePath PackageFileOf(string packageId)
{
    // Matched by name rather than by glob: SodaFlow.* would also match SodaFlow.Core and every
    // other package here. dotnet pack names a file Id.Version.nupkg, so what follows the id and its
    // dot is the start of the version.
    //
    // This excludes *.symbols.nupkg. IncludeSymbols makes that legacy format, which nuget.org refuses.
    // No project sets it now, because each assembly carries its PDB. The check keeps the match to one
    // file if the setting comes back.
    var packages = GetFiles($"{artifactsDirectory.Path}/*.nupkg")
        .Where(p => !p.GetFilename().FullPath.EndsWith(".symbols.nupkg", StringComparison.OrdinalIgnoreCase))
        .Where(p =>
        {
            var name = p.GetFilename().FullPath;
            return name.StartsWith(packageId + ".", StringComparison.OrdinalIgnoreCase) &&
                   name.Length > packageId.Length + 1 &&
                   char.IsDigit(name[packageId.Length + 1]);
        })
        .ToList();

    if (packages.Count != 1)
    {
        throw new Exception(
            $"Expected exactly one {packageId} package in artifacts, found {packages.Count}.");
    }

    return packages[0];
}

// The dependencies that the nuspec of a package declares, each with the lowest version of its
// range. Each target framework has its own group, thus a dependency can occur more than once.
List<(string Id, string Version)> DependenciesOf(FilePath package) =>
    NuspecOf(package)
        .Descendants()
        .Where(element => element.Name.LocalName == "dependency")
        .Select(element => (
            Id: element.Attribute("id")?.Value
                ?? throw new Exception($"A dependency in {package.GetFilename()} has no id."),
            Version: LowestVersionOf(element.Attribute("version")?.Value ?? string.Empty)))
        .Distinct()
        .ToList();

// The versions in the nuspec of a package that nuget.org refuses: the version of the package, and each
// bound of each dependency range. The rule is in ManifestValidator.cs of NuGet/NuGetGallery. A version
// must be SemVer 2.0.0, or a version that NuGet 2.x clients can read. For NuGet, a SemVer 2.0.0 version
// has build metadata, or a prerelease label with a dot. A NuGet 2.x version matches the expression
// below, with its case ignored: its label starts with a letter. Thus, nuget.org refuses 7.0.0-0.
List<string> VersionsThatNuGetOrgRefuses(FilePath package)
{
    var nuspec = NuspecOf(package);
    var packageVersions = nuspec
        .Descendants()
        .Where(element =>
            element.Name.LocalName == "version" && element.Parent?.Name.LocalName == "metadata")
        .Select(element => element.Value.Trim());
    var dependencyBounds = nuspec
        .Descendants()
        .Where(element => element.Name.LocalName == "dependency")
        .SelectMany(element => (element.Attribute("version")?.Value ?? string.Empty)
            .Trim()
            .Trim('[', ']', '(', ')')
            .Split(',')
            .Select(bound => bound.Trim())
            .Where(bound => bound.Length > 0));

    return packageVersions
        .Concat(dependencyBounds)
        .Where(version => !IsVersionThatNuGetOrgAccepts(version))
        .Distinct()
        .ToList();
}

bool IsVersionThatNuGetOrgAccepts(string version)
{
    if (version.Contains('+'))
    {
        return true;
    }

    var dash = version.IndexOf('-');
    if (dash >= 0 && version.Substring(dash + 1).Contains('.'))
    {
        return true;
    }

    return Regex.IsMatch(
        version,
        @"^\d+(\s*\.\s*\d+){0,3}(-[a-z][0-9a-z-]*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

// The lowest version that a NuGet range accepts. A version with no brackets is the lowest version. A
// range with no lowest version, or one that does not include it, has no one version to look for.
string LowestVersionOf(string range)
{
    var text = range.Trim();
    if (text.StartsWith("[", StringComparison.Ordinal))
    {
        text = text.Substring(1).Split(',', ']')[0].Trim();
    }
    else if (text.StartsWith("(", StringComparison.Ordinal))
    {
        text = string.Empty;
    }

    if (text.Length == 0)
    {
        throw new Exception(
            $"The range '{range}' has no lowest version that it includes, so there is no version to look for.");
    }

    return text;
}

// True when the feed has the version of a package. For nuget.org, that is true only after it
// validates and indexes the package, and not when it accepts the push. A folder feed is for a
// rehearsal.
async Task<bool> IsOnFeed(HttpClient client, string id, string version)
{
    // The feed keeps IDs and versions in lowercase, and a version with no build metadata.
    var lowerId = id.ToLowerInvariant();
    var lowerVersion = version.Split('+')[0].ToLowerInvariant();

    var flatContainer = await FlatContainerOf(client);
    if (flatContainer == null)
    {
        return FolderFeedHas(lowerId, lowerVersion);
    }

    // The flat container gives the versions of a package. A package with no versions gives 404.
    var versionsAddress = new Uri(flatContainer, $"{lowerId}/index.json");
    using var response = await client.GetAsync(versionsAddress);
    if (response.StatusCode == HttpStatusCode.NotFound)
    {
        return false;
    }

    response.EnsureSuccessStatusCode();

    using var versions = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    return versions.RootElement.GetProperty("versions")
        .EnumerateArray()
        .Any(listed => string.Equals(listed.GetString(), lowerVersion, StringComparison.OrdinalIgnoreCase));
}

// The address of the flat container of the feed, with a slash at the end, or null when the feed is a folder. The
// flat container gives the versions of a package and the package files. The service index of the feed gives its
// address.
async Task<Uri> FlatContainerOf(HttpClient client)
{
    var source = FeedUrl();
    if (source == null)
    {
        return null;
    }

    using var index = JsonDocument.Parse(await client.GetStringAsync(source));
    var baseAddress = index.RootElement.GetProperty("resources")
        .EnumerateArray()
        .Where(resource => resource.GetProperty("@type").GetString() == "PackageBaseAddress/3.0.0")
        .Select(resource => resource.GetProperty("@id").GetString())
        .FirstOrDefault()
        ?? throw new Exception($"The service index at {nugetSource} has no PackageBaseAddress/3.0.0 resource.");

    return new Uri(baseAddress.TrimEnd('/') + "/");
}

// dotnet nuget push puts a package at the top of a folder feed, with the case of its ID. Thus, this
// compares the name with no case, which also holds on a file system that has case.
bool FolderFeedHas(string lowerId, string lowerVersion)
{
    var name = $"{lowerId}.{lowerVersion}.nupkg";
    return System.IO.Directory.EnumerateFiles(FeedFolder(), "*.nupkg")
        .Any(file => string.Equals(System.IO.Path.GetFileName(file), name, StringComparison.OrdinalIgnoreCase));
}

// The full path of the feed when it is a folder.
string FeedFolder()
{
    var folder = MakeAbsolute(Directory(nugetSource)).FullPath;
    if (!System.IO.Directory.Exists(folder))
    {
        throw new Exception($"The feed {nugetSource} is not a URL, and no folder of that name exists.");
    }

    return folder;
}

// nuget.org accepts a package whose dependency it does not have, and nobody can replace a version
// on it. The tag build of a package can push before the tag build of its dependency, or the build
// of the dependency can fail. Thus, before the push, this check reads the dependencies from the
// package itself, and it does not use the tags. Each dependency that is a package of this repository
// must be on the feed at the lowest version of its range. The publish job has no history, and this
// check needs none.
Task("Verify-Published-Dependencies")
    .Description("Fails when the package to publish depends on a package here that is not on the feed yet.")
    .Does(async () =>
{
    var tag = ReleaseTag();
    if (string.IsNullOrEmpty(tag))
    {
        Information("Not a tag build, and no --tag was given - nothing to check.");
        return;
    }

    var packages = PackagesByPrefix();
    var (packageId, _) = PackageOfTag(tag, packages);
    Information("Tag '{0}' releases {1}.", tag, packageId);

    var package = PackageFileOf(packageId);
    var ours = new HashSet<string>(packages.Values.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
    var dependencies = DependenciesOf(package).Where(dependency => ours.Contains(dependency.Id)).ToList();

    using var client = new HttpClient();
    var missing = new List<string>();
    foreach (var (id, version) in dependencies)
    {
        if (await IsOnFeed(client, id, version))
        {
            Information("{0} {1} is on {2}.", id, version, nugetSource);
        }
        else
        {
            missing.Add($"{id} {version}");
        }
    }

    if (missing.Count > 0)
    {
        throw new Exception(
            $"{package.GetFilename()} depends on packages of this repository that are not on {nugetSource} yet:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, missing.Select(entry => "  " + entry)) + Environment.NewLine +
            "Nothing was pushed. Wait until the feed lists each one, then run the failed jobs of this run " +
            "again. The \"How to release\" section of CONTRIBUTING.md gives the steps.");
    }

    if (dependencies.Count == 0)
    {
        Information("{0} depends on no package of this repository.", package.GetFilename());
    }
    else
    {
        Information(
            "{0} depends on {1} package(s) of this repository, and the feed has each one.",
            package.GetFilename(),
            dependencies.Count);
    }
});

// A package of this repository calls internal members of a different package of this repository through
// InternalsVisibleTo. Each package accepts such a dependency up to its next major. Thus, NuGet puts a published package
// on each later minor or patch of its dependencies. When this build changes an internal member that a published package
// calls, that package fails at run time, for example with MissingMethodException. The build compiles all assemblies of
// this repository together, thus no compile error shows the problem. B114 was such a problem.
//
// This check reads each stable version of each package of this repository from the feed, in the major of the next
// release of that package. It reads each assembly under lib/<framework>/ of that version. Each reference from it into
// an assembly of this repository must resolve against the packed assemblies of the same framework. The check fails for
// a missing type or member, and for a method that changed between static and instance. It also fails for a type or a
// member that the published assembly cannot see. It sees signatures only, and not a change of behavior.
//
// A published assembly also has types that implement an internal interface of a different package, such as ILastAction.
// Other types derive from one of its classes, such as ScheduledTimer. When this build gives such an interface a new
// member, no reference shows it, and the published type does not load. Thus, the check also looks for each abstract
// member that a published type does not implement. See ProblemsOfDefinedTypes.
//
// The check reads each stable version of the major, and not only the newest. Each one can go on this build, thus a
// forwarder stays until the next major. A prerelease makes no such promise, thus the check does not read it.
//
// The major is that of the next release, and not that of the packed version. In a build with no tag, MinVerIgnoreHeight
// gives each package the version of its last tag. Thus, during the work for a major, the packed version is in the
// earlier major. The next release is the higher of the packed version and the newest version in the
// PackageReleaseNotes.md of the project. When the notes start a section for the next major, the check thus reads no
// version of the earlier major.
//
// The range of a dependency of a published package can exclude the next release of that dependency. NuGet then does not
// pair them, thus the check does not check that pair. When a published package gets a package of this build only
// through a different package, the check compares them. NuGet can pair them, for example when the core moves to the
// next major and the package between them does not.
//
// When the next release of the dependency is past the end of the range, the check fails. The check reads the published
// packages in the major of the next release of the package. Thus, such a package stays in its major while its
// dependency starts the next one, and it must start its next major too. A dependency before the start of the range is
// correct on a maintenance branch, where a published package of the later line needs a later dependency.
//
// The check compares each published assembly with the assemblies of this build for the same framework. A consumer on
// that framework gets that pair. When this build packs no assembly with a referenced name for that framework, the check
// fails. NuGet then gives the consumer the assembly of a different framework, and the check cannot tell which one.
// Thus, a person must decide. When this build adds a framework, NuGet can also pair a published assembly with an
// assembly of the new framework. The check does not check that pair.
//
// The check runs in each build after Pack, and not only for a tag. Thus, a pull request that breaks a published package
// fails before it merges. With --nuget-source=<folder>, it reads the published versions from that folder.
Task("Verify-Binary-Compatibility")
    .Description(
        "Fails when an assembly of a published package of this repository refers to a type or a member that the " +
        "packed assemblies do not have, or do not let it see, or has a type that does not load on them.")
    .IsDependentOn("Pack")
    .Does(async () =>
{
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();

    var built = PackagesByPrefix().Values
        .Select(package => BuiltPackageOf(package.Id, package.Project))
        .OrderBy(package => package.Id, StringComparer.Ordinal)
        .ToList();

    var packageOfAssembly = new Dictionary<string, BuiltPackage>(StringComparer.OrdinalIgnoreCase);
    foreach (var package in built)
    {
        var names = package.Assemblies.Select(assembly => assembly.Name).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (packageOfAssembly.TryGetValue(name, out var other))
            {
                throw new Exception($"{other.Id} and {package.Id} both pack an assembly named {name}.");
            }

            packageOfAssembly.Add(name, package);
        }
    }

    var resolvers = built
        .SelectMany(package => package.Assemblies)
        .GroupBy(assembly => assembly.Framework, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(
            group => group.Key,
            group => new BuiltAssemblyResolver(
                group.ToDictionary(
                    assembly => assembly.Name,
                    assembly => assembly.Image,
                    StringComparer.OrdinalIgnoreCase)),
            StringComparer.OrdinalIgnoreCase);

    var failures = new List<string>();
    var leftBehind = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
    var publishedDependencies = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
    var assemblyCount = 0;
    var referenceCount = 0;
    var typeCount = 0;
    var downloadCount = 0;
    var downloadBytes = 0L;
    try
    {
        using var client = new HttpClient();
        var flatContainer = await FlatContainerOf(client);

        foreach (var package in built)
        {
            var major = package.Version.Split('.')[0];
            var versions = (await FeedVersionsOf(client, flatContainer, package.Id))
                .Where(version => IsSemVer(version) && version.Split('.')[0] == major)
                .OrderBy(version => version, Comparer<string>.Create(CompareSemVer))
                .ToList();
            var stable = versions.Where(version => !IsPrerelease(version)).ToList();

            Information(
                "{0}: the next release is {1}, and this build packs {2}.",
                package.Id,
                package.Version,
                package.PackedVersion);
            foreach (var prerelease in versions.Where(IsPrerelease))
            {
                Information("  {0} {1} is a prerelease. The check does not read it.", package.Id, prerelease);
            }

            if (stable.Count == 0)
            {
                Information(
                    "  {0} has no stable version {1}.x of {2}. There is nothing to check.",
                    nugetSource,
                    major,
                    package.Id);
                continue;
            }

            foreach (var version in stable)
            {
                var image = await FeedPackageOf(client, flatContainer, package.Id, version);
                downloadCount++;
                downloadBytes += image.Length;

                using var archive = new ZipArchive(new System.IO.MemoryStream(image), ZipArchiveMode.Read);
                var ranges = NuspecOf(archive)
                    .Descendants()
                    .Where(element => element.Name.LocalName == "dependency")
                    .ToLookup(
                        element => element.Attribute("id")?.Value ?? string.Empty,
                        element => element.Attribute("version")?.Value ?? string.Empty,
                        StringComparer.OrdinalIgnoreCase);

                AddTo(publishedDependencies, package.Id, built
                    .Where(target => ranges.Contains(target.Id))
                    .Select(target => target.Id));
                AddTo(leftBehind, package.Id, built
                    .Where(target => ranges[target.Id].Any(range => IsPastRange(range, target.Version)))
                    .Select(target => $"{target.Id} {target.Version}"));

                foreach (var published in LibraryAssembliesOf(archive))
                {
                    if (!resolvers.TryGetValue(published.Framework, out var resolver))
                    {
                        resolver = new BuiltAssemblyResolver(new Dictionary<string, byte[]>());
                        resolvers.Add(published.Framework, resolver);
                    }

                    var subject = $"{package.Id} {version} {published.Framework} {published.Name}.dll";
                    var result = CheckPublishedAssembly(
                        subject: subject,
                        published: published,
                        resolver: resolver,
                        packageOfAssembly: packageOfAssembly,
                        ranges: ranges);

                    assemblyCount++;
                    referenceCount += result.References;
                    typeCount += result.Types;
                    failures.AddRange(result.Failures);
                    Information("  {0}", result.Summary);
                }
            }
        }
    }
    finally
    {
        foreach (var resolver in resolvers.Values)
        {
            resolver.Dispose();
        }
    }

    Information(
        "Checked {0} references and {1} types of {2} published assemblies: {3} bad. Downloaded {4} packages, " +
        "{5:N0} bytes, in {6:N1} s.",
        referenceCount,
        typeCount,
        assemblyCount,
        failures.Count,
        downloadCount,
        downloadBytes,
        stopwatch.Elapsed.TotalSeconds);

    static void AddTo<TSet>(IDictionary<string, TSet> sets, string id, IEnumerable<string> entries)
        where TSet : ISet<string>, new()
    {
        foreach (var entry in entries)
        {
            if (!sets.TryGetValue(id, out var set))
            {
                set = new TSet();
                sets.Add(id, set);
            }

            set.Add(entry);
        }
    }

    // When a package must start its next major, each package that depends on it must do so too. The packages are in the
    // order of their names, and not of their references. Thus, this repeats until a pass finds no more.
    var count = 0;
    while (leftBehind.Count > count)
    {
        count = leftBehind.Count;
        var following = publishedDependencies
            .Where(package => !leftBehind.ContainsKey(package.Key))
            .Select(package => (Id: package.Key, Causes: package.Value.Where(leftBehind.ContainsKey).ToList()))
            .Where(package => package.Causes.Count > 0)
            .ToList();
        foreach (var (id, causes) in following)
        {
            AddTo(leftBehind, id, causes.Select(cause => $"the next major of {cause}"));
        }
    }

    var problems = new List<string>();
    if (leftBehind.Count > 0)
    {
        problems.Add(
            "Packages of this repository stay in a major that does not accept the next release of a package that they " +
            "depend on:" + Environment.NewLine +
            string.Join(
                Environment.NewLine,
                leftBehind.Select(package =>
                    $"  {package.Key}: its published versions do not accept {string.Join(", ", package.Value)}.")) +
            Environment.NewLine +
            "Start a section for the next major at the top of the PackageReleaseNotes.md of each one. \"Why a wrapper " +
            "and its core move together\" in CONTRIBUTING.md gives the rule.");
    }

    if (failures.Count > 0)
    {
        problems.Add(
            "Published assemblies of this repository refer to types or members that this build does not have, or " +
            "does not let them see, or have types that do not load on this build:" + Environment.NewLine +
            string.Join(Environment.NewLine, failures.Select(failure => "  " + failure)) + Environment.NewLine +
            "Each published package accepts the packages of this build, thus NuGet can pair them, and each call " +
            "and type above then fails at run time. Keep the old member as a forwarder to the new one until the next " +
            "major, with a comment that names the published packages that call it. Put a new abstract member on a new " +
            "interface, and not on one that a published type implements. Or, to release the change in the next " +
            "major, start a section for that major at the top of the PackageReleaseNotes.md of each package that it " +
            "changes, and of each package in the list above. \"Why a wrapper and its core move together\" in " +
            "CONTRIBUTING.md gives the rule.");
    }

    if (problems.Count > 0)
    {
        throw new Exception(string.Join(Environment.NewLine, problems));
    }
});

// One assembly under lib/<framework>/ of a package. The name is the file name without .dll.
sealed record PackageAssembly(string Framework, string Name, byte[] Image);

// A package that this build packed: the version in its file, the version of its next release, and its assemblies.
sealed record BuiltPackage(string Id, string PackedVersion, string Version, IReadOnlyList<PackageAssembly> Assemblies);

// Resolves each assembly of this build from its image in the package. It resolves each other assembly as Mono.Cecil
// does by default. The check needs that only to look for a member in a base type from the framework.
sealed class BuiltAssemblyResolver : DefaultAssemblyResolver
{
    private readonly IReadOnlyDictionary<string, byte[]> images;
    private readonly Dictionary<string, AssemblyDefinition> assemblies =
        new Dictionary<string, AssemblyDefinition>(StringComparer.OrdinalIgnoreCase);

    public BuiltAssemblyResolver(IReadOnlyDictionary<string, byte[]> images)
    {
        this.images = images;
    }

    public bool Has(string name) => this.images.ContainsKey(name);

    public override AssemblyDefinition Resolve(AssemblyNameReference name)
    {
        if (!this.images.TryGetValue(name.Name, out var image))
        {
            return base.Resolve(name);
        }

        if (!this.assemblies.TryGetValue(name.Name, out var assembly))
        {
            assembly = AssemblyDefinition.ReadAssembly(
                new System.IO.MemoryStream(image),
                new ReaderParameters { AssemblyResolver = this });
            this.assemblies.Add(name.Name, assembly);
        }

        return assembly;
    }

    protected override void Dispose(bool disposing)
    {
        foreach (var assembly in this.assemblies.Values)
        {
            assembly.Dispose();
        }

        this.assemblies.Clear();
        base.Dispose(disposing);
    }
}

// How far a type or a member is visible outside its assembly. A protected member counts as public, because only a
// derived type can refer to it.
enum Visibility
{
    Public,
    Internal,
    Private,
}

// The package of an id in artifacts, with the version of its next release and its assemblies.
BuiltPackage BuiltPackageOf(string id, FilePath project)
{
    using var archive = ZipFile.OpenRead(PackageFileOf(id).FullPath);
    var packedVersion = NuspecValue(NuspecOf(archive), "version");
    return new BuiltPackage(
        Id: id,
        PackedVersion: packedVersion,
        Version: NextReleaseOf(project, packedVersion),
        Assemblies: LibraryAssembliesOf(archive));
}

// The version of the next release of a package. It is the higher of the packed version and the newest version in the
// PackageReleaseNotes.md of the project. The newest version is the first line of the notes. The pack in
// src/Directory.Build.props starts the notes of a package there.
string NextReleaseOf(FilePath project, string packedVersion)
{
    var newest = NewestNotesVersionOf(project);
    return CompareSemVer(newest, packedVersion) > 0 ? newest : packedVersion;
}

FilePath NotesFileOf(FilePath project) => project.GetDirectory().CombineWithFilePath("PackageReleaseNotes.md");

// The version on the first line of the release notes of a package.
string NewestNotesVersionOf(FilePath project)
{
    var notes = NotesFileOf(project).FullPath;
    var newest = System.IO.File.ReadLines(notes).FirstOrDefault()?.Trim() ?? string.Empty;
    if (!IsSemVer(newest))
    {
        throw new Exception(
            $"The first line of {notes} is '{newest}', which is not a version. The newest section of the notes " +
            "starts with its version on a line of its own.");
    }

    return newest;
}

byte[] ImageOf(ZipArchiveEntry entry)
{
    using var stream = entry.Open();
    using var memory = new System.IO.MemoryStream();
    stream.CopyTo(memory);
    return memory.ToArray();
}

// Checks that the analyzer and its code fixes are in the folder of the Roslyn version that they reference, as in
// analyzers/dotnet/roslyn4.8/cs. The SDK gives an analyzer of that folder only to a compiler of that version or a later
// one. When the folder has an older version, an older compiler gets the analyzer and gives CS9057. When it has a later
// version, a compiler that can run the analyzer does not get it, with no message.
void VerifyAnalyzerFolder(FilePath package)
{
    using var archive = ZipFile.OpenRead(package.FullPath);
    var found = archive.Entries
        .Where(entry =>
            entry.FullName.StartsWith("analyzers/", StringComparison.OrdinalIgnoreCase) &&
            entry.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        .Select(entry => entry.FullName)
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToList();
    var expected = new[] { "SodaFlow.Analyzers.CodeFixes.dll", "SodaFlow.Analyzers.dll" }
        .Select(name =>
        {
            var entry = archive.Entries.SingleOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new Exception($"{package.GetFilename()} has no {name}.");
            using var module = ModuleDefinition.ReadModule(new System.IO.MemoryStream(ImageOf(entry)));
            var roslyn = module.AssemblyReferences
                .Where(reference => reference.Name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal))
                .Max(reference => reference.Version)
                ?? throw new Exception($"{name} references no Roslyn.");
            return $"analyzers/dotnet/roslyn{roslyn.Major}.{roslyn.Minor}/cs/{name}";
        })
        .OrderBy(name => name, StringComparer.Ordinal)
        .ToList();

    if (!found.SequenceEqual(expected, StringComparer.Ordinal))
    {
        throw new Exception(
            $"{package.GetFilename()} has its analyzers in {string.Join(", ", found)}. The Roslyn version that they " +
            $"reference gives {string.Join(", ", expected)}. Change AnalyzerPackagePath in SodaFlow.csproj.");
    }

    Information("The analyzers of {0} are in the folder of their Roslyn: {1}", package.GetFilename(), string.Join(", ", found));
}

// Each assembly under lib/<framework>/ of a package, in the order of the framework and the name. A package names each
// entry with forward slashes.
List<PackageAssembly> LibraryAssembliesOf(ZipArchive archive)
{
    return archive.Entries
        .Select(entry => (Entry: entry, Parts: entry.FullName.Split('/')))
        .Where(pair =>
            pair.Parts.Length == 3 &&
            string.Equals(pair.Parts[0], "lib", StringComparison.OrdinalIgnoreCase) &&
            pair.Parts[2].EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        .Select(pair => new PackageAssembly(
            Framework: pair.Parts[1],
            Name: System.IO.Path.GetFileNameWithoutExtension(pair.Parts[2]),
            Image: ImageOf(pair.Entry)))
        .OrderBy(assembly => assembly.Framework, StringComparer.Ordinal)
        .ThenBy(assembly => assembly.Name, StringComparer.Ordinal)
        .ToList();
}

// True for the name of an assembly of this repository. Each one starts with SodaFlow.
bool IsAssemblyOfThisRepository(string name) =>
    string.Equals(name, "SodaFlow", StringComparison.Ordinal) || name.StartsWith("SodaFlow.", StringComparison.Ordinal);

// Checks each reference from one published assembly into the assemblies of this build for its framework. It also checks
// each type of it that derives from or implements one of theirs. It gives the line to print, the number of references
// and of types that it checked, and a line for each failure.
(string Summary, int References, int Types, List<string> Failures) CheckPublishedAssembly(
    string subject,
    PackageAssembly published,
    BuiltAssemblyResolver resolver,
    IReadOnlyDictionary<string, BuiltPackage> packageOfAssembly,
    ILookup<string, string> ranges)
{
    // On one line: the Cake preprocessor reads a using statement over more than one line as a using directive.
    var parameters = new ReaderParameters { AssemblyResolver = resolver };
    using var module = ModuleDefinition.ReadModule(new System.IO.MemoryStream(published.Image), parameters);

    var failures = new List<string>();
    var checkedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var checkedPackages = new List<string>();
    var skippedPackages = new List<string>();

    // NuGet pairs the published package with a target that its ranges do not name, or that one of them includes.
    bool IsPaired(BuiltPackage target) =>
        !ranges.Contains(target.Id) || ranges[target.Id].Any(range => RangeIncludes(range, target.Version));

    foreach (var name in module.AssemblyReferences
                 .Select(reference => reference.Name)
                 .Where(IsAssemblyOfThisRepository)
                 .OrderBy(name => name, StringComparer.Ordinal))
    {
        if (!resolver.Has(name))
        {
            failures.Add($"{subject}: this build packs no {name}.dll for {published.Framework}.");
            continue;
        }

        var target = packageOfAssembly[name];
        if (!IsPaired(target))
        {
            var accepted = string.Join(" and ", ranges[target.Id].Distinct());
            skippedPackages.Add($"{target.Id} {target.Version}, outside {accepted}");
            continue;
        }

        checkedNames.Add(name);
        checkedPackages.Add($"{target.Id} {target.Version}");
    }

    bool IsChecked(IMetadataScope scope) =>
        scope is AssemblyNameReference assembly && checkedNames.Contains(assembly.Name);

    var friend = module.Assembly.Name.Name;
    var references = 0;
    foreach (var type in module.GetTypeReferences().Where(type => IsChecked(type.Scope)))
    {
        references++;
        var problem = ProblemOfType(type, friend);
        if (problem != null)
        {
            failures.Add($"{subject}: {problem}");
        }
    }

    // A method of an array type is a method of the runtime, and not of the element type.
    foreach (var member in module.GetMemberReferences()
                 .Where(member =>
                     member.DeclaringType is not ArrayType &&
                     IsChecked(member.DeclaringType?.GetElementType().Scope)))
    {
        references++;
        var problem = ProblemOfMember(member, friend);
        if (problem != null)
        {
            failures.Add($"{subject}: {problem}");
        }
    }

    // A base class or an interface can come from a package that the assembly does not reference, through a type of a
    // package between them. Thus, this takes each package of the build that is paired, and not only checkedNames.
    var (types, typeProblems) = ProblemsOfDefinedTypes(
        module,
        name =>
            name != friend &&
            resolver.Has(name) &&
            packageOfAssembly.TryGetValue(name, out var target) &&
            IsPaired(target));
    failures.AddRange(typeProblems.Select(problem => $"{subject}: {problem}"));

    var summary = $"{subject}: {types} types on, and {references} references into, " +
                  (checkedPackages.Count == 0 ? "no package of this build" : string.Join(" and ", checkedPackages)) +
                  $", {failures.Count} bad." +
                  (skippedPackages.Count == 0
                      ? string.Empty
                      : $" Not paired with {string.Join("; ", skippedPackages)}.");
    return (summary, references, types, failures);
}

// The problem of a reference to a type, or null when it resolves and the referring assembly can see it.
string ProblemOfType(TypeReference reference, string friend)
{
    TypeDefinition definition;
    try
    {
        definition = reference.Resolve();
    }
    catch (Exception exception)
    {
        return $"type {reference.FullName} does not resolve: {exception.Message}";
    }

    return definition == null
        ? $"missing type {reference.FullName} in {reference.Scope.Name}"
        : VisibilityProblemOf(
            what: $"type {reference.FullName}",
            visibility: VisibilityOf(definition),
            owner: definition.Module.Assembly,
            friend: friend);
}

// The problem of a reference to a method or a field, or null when it resolves and the referring assembly can see it.
string ProblemOfMember(MemberReference reference, string friend)
{
    try
    {
        switch (reference)
        {
            case MethodReference method:
                var methodDefinition = method.Resolve();
                if (methodDefinition == null)
                {
                    return $"missing method {method.FullName}";
                }

                if (methodDefinition.IsStatic == method.HasThis)
                {
                    return $"method {method.FullName} changed between static and instance";
                }

                return VisibilityProblemOf(
                    what: $"method {method.FullName}",
                    visibility: VisibilityOf(
                        isPublic: methodDefinition.IsPublic ||
                                  methodDefinition.IsFamily ||
                                  methodDefinition.IsFamilyOrAssembly,
                        isInternal: methodDefinition.IsAssembly || methodDefinition.IsFamilyAndAssembly),
                    owner: methodDefinition.Module.Assembly,
                    friend: friend);

            case FieldReference field:
                var fieldDefinition = field.Resolve();
                if (fieldDefinition == null)
                {
                    return $"missing field {field.FullName}";
                }

                return VisibilityProblemOf(
                    what: $"field {field.FullName}",
                    visibility: VisibilityOf(
                        isPublic: fieldDefinition.IsPublic ||
                                  fieldDefinition.IsFamily ||
                                  fieldDefinition.IsFamilyOrAssembly,
                        isInternal: fieldDefinition.IsAssembly || fieldDefinition.IsFamilyAndAssembly),
                    owner: fieldDefinition.Module.Assembly,
                    friend: friend);

            default:
                return null;
        }
    }
    catch (Exception exception)
    {
        return $"{reference.FullName} does not resolve: {exception.Message}";
    }
}

Visibility VisibilityOf(bool isPublic, bool isInternal) =>
    isPublic ? Visibility.Public : isInternal ? Visibility.Internal : Visibility.Private;

// The visibility of a type: the lowest visibility of the type and of each type that contains it.
Visibility VisibilityOf(TypeDefinition type)
{
    if (!type.IsNested)
    {
        return type.IsPublic ? Visibility.Public : Visibility.Internal;
    }

    var own = VisibilityOf(
        isPublic: type.IsNestedPublic || type.IsNestedFamily || type.IsNestedFamilyOrAssembly,
        isInternal: type.IsNestedAssembly || type.IsNestedFamilyAndAssembly);
    var outer = VisibilityOf(type.DeclaringType);
    return own > outer ? own : outer;
}

// Null when the assembly named friend can see a type or a member, or else the reason that it cannot. An internal one is
// visible only when its assembly names friend in InternalsVisibleTo.
string VisibilityProblemOf(string what, Visibility visibility, AssemblyDefinition owner, string friend)
{
    switch (visibility)
    {
        case Visibility.Public:
            return null;
        case Visibility.Private:
            return $"{what} is private";
        default:
            var granted = owner.CustomAttributes
                .Where(attribute =>
                    attribute.AttributeType.FullName == "System.Runtime.CompilerServices.InternalsVisibleToAttribute")
                .Select(attribute => attribute.ConstructorArguments[0].Value as string ?? string.Empty)
                .Any(name => string.Equals(name.Split(',')[0].Trim(), friend, StringComparison.OrdinalIgnoreCase));
            return granted
                ? null
                : $"{what} is internal, and {owner.Name.Name} does not name {friend} in InternalsVisibleTo";
    }
}

// A type with its type arguments, each one as the text that NameOf gives.
sealed record TypeInstance(TypeDefinition Definition, IReadOnlyList<string> Arguments);

// The problems of the types that a published assembly defines. A problem is an abstract member that a type does not
// implement, or a base class that is now sealed. No reference of the published assembly shows such a problem. The
// runtime finds it when it loads the type, and throws a TypeLoadException. This looks only at members of the other
// assemblies that isChecked accepts. It leaves out a type that also uses an assembly of this repository that isChecked
// refuses. NuGet does not pair that assembly with this one.
//
// It compares names and signatures with the type arguments in place, as the runtime does. A member implements a member
// of an interface when it names that member in an explicit implementation. It also does so when it is public and
// virtual and has the same name and signature. An abstract member of a base class needs an override in a class that is
// not abstract.
(int Types, List<string> Problems) ProblemsOfDefinedTypes(ModuleDefinition module, Func<string, bool> isChecked)
{
    var problems = new List<string>();
    var typeCount = 0;
    foreach (var type in module.GetTypes().Where(type => type.IsClass && type.BaseType != null))
    {
        // The type first, then its base class, and so on, up to the first class from outside this repository.
        var classes = new List<TypeInstance>();
        for (var current = new TypeInstance(type, type.GenericParameters.Select(NameOfOwnParameter).ToList());
             current != null;
             current = InstanceOf(current.Definition.BaseType, current.Arguments))
        {
            classes.Add(current);
        }

        var interfaces = new Dictionary<string, TypeInstance>(StringComparer.Ordinal);
        foreach (var item in classes)
        {
            AddInterfaces(item);
        }

        var owners = classes.Concat(interfaces.Values).ToList();
        if (!owners.Any(owner => isChecked(AssemblyOf(owner))) ||
            owners.Any(owner =>
                IsAssemblyOfThisRepository(AssemblyOf(owner)) &&
                AssemblyOf(owner) != module.Assembly.Name.Name &&
                !isChecked(AssemblyOf(owner))))
        {
            continue;
        }

        typeCount++;
        if (classes.Count > 1 && classes[1].Definition.IsSealed && isChecked(AssemblyOf(classes[1])))
        {
            problems.Add($"type {type.FullName} derives from {NameOfInstance(classes[1])}, which is sealed");
        }

        var explicitlyImplemented = new HashSet<string>(
            owners.SelectMany(owner => owner.Definition.Methods
                .Where(method => !method.IsAbstract)
                .SelectMany(method => method.Overrides)
                .Select(target => NameOfMember(target, owner.Arguments))),
            StringComparer.Ordinal);
        var publicSignatures = new HashSet<string>(
            classes.SelectMany(owner => owner.Definition.Methods
                .Where(method => method.IsVirtual && method.IsPublic)
                .Select(method => SignatureOf(method, owner.Arguments))),
            StringComparer.Ordinal);
        problems.AddRange(
            from owner in interfaces.Values
            where isChecked(AssemblyOf(owner))
            from method in owner.Definition.Methods
            where method.IsAbstract &&
                  !explicitlyImplemented.Contains(NameOfMember(method, owner)) &&
                  !publicSignatures.Contains(SignatureOf(method, owner.Arguments))
            select $"type {type.FullName} does not implement {NameOfMember(method, owner)}");

        if (type.IsAbstract)
        {
            continue;
        }

        // From the type to the base classes, thus each override comes before the member that it overrides.
        var overridden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var owner in classes)
        {
            foreach (var method in owner.Definition.Methods.Where(method => method.IsVirtual))
            {
                var signature = SignatureOf(method, owner.Arguments);
                if (!method.IsAbstract)
                {
                    overridden.Add(signature);
                }
                else if (isChecked(AssemblyOf(owner)) &&
                         !overridden.Contains(signature) &&
                         !explicitlyImplemented.Contains(NameOfMember(method, owner)))
                {
                    problems.Add($"type {type.FullName} does not override {NameOfMember(method, owner)}");
                }
            }
        }

        void AddInterfaces(TypeInstance owner)
        {
            foreach (var implementation in owner.Definition.Interfaces)
            {
                var instance = InstanceOf(implementation.InterfaceType, owner.Arguments);
                if (instance != null && interfaces.TryAdd(NameOfInstance(instance), instance))
                {
                    AddInterfaces(instance);
                }
            }
        }
    }

    return (typeCount, problems);

    static string AssemblyOf(TypeInstance instance) => instance.Definition.Module.Assembly.Name.Name;
}

// The definition of a referenced type with its type arguments, which replace the type parameters of the type that has
// the reference. It is null for a type from outside this repository, because such a type has no member to check. It is
// also null for a type of this repository that is missing, which the check of the references reports.
TypeInstance InstanceOf(TypeReference reference, IReadOnlyList<string> arguments)
{
    if (reference == null ||
        reference.GetElementType().Scope is AssemblyNameReference assembly &&
        !IsAssemblyOfThisRepository(assembly.Name))
    {
        return null;
    }

    TypeDefinition definition;
    try
    {
        definition = reference.Resolve();
    }
    catch (AssemblyResolutionException)
    {
        return null;
    }

    return definition == null ? null : new TypeInstance(definition, ArgumentsOf(reference, arguments));
}

IReadOnlyList<string> ArgumentsOf(TypeReference reference, IReadOnlyList<string> arguments) =>
    reference is GenericInstanceType instance
        ? instance.GenericArguments.Select(argument => NameOf(argument, arguments)).ToList()
        : Array.Empty<string>();

string NameOfOwnParameter(GenericParameter parameter) => $"!{parameter.Position}";

string NameOfInstance(TypeInstance instance) => NameWithArguments(instance.Definition.FullName, instance.Arguments);

string NameWithArguments(string name, IReadOnlyCollection<string> arguments) =>
    arguments.Count == 0 ? name : $"{name}<{string.Join(",", arguments)}>";

// A type as text, with the arguments in place of the type parameters of the type around it. A type parameter of a
// method has only its position, because an implementation can give it another name.
string NameOf(TypeReference type, IReadOnlyList<string> arguments) =>
    type switch
    {
        GenericParameter { Type: GenericParameterType.Method } parameter => $"!!{parameter.Position}",
        GenericParameter parameter => arguments[parameter.Position],
        GenericInstanceType instance =>
            NameWithArguments(instance.ElementType.FullName, ArgumentsOf(instance, arguments).ToList()),
        ArrayType array => $"{NameOf(array.ElementType, arguments)}[{new string(',', array.Rank - 1)}]",
        ByReferenceType reference => $"{NameOf(reference.ElementType, arguments)}&",
        PointerType pointer => $"{NameOf(pointer.ElementType, arguments)}*",
        IModifierType modifier =>
            $"{NameOf(modifier.ElementType, arguments)} mod({NameOf(modifier.ModifierType, arguments)})",
        _ => type.FullName,
    };

string SignatureOf(MethodReference method, IReadOnlyList<string> arguments) =>
    $"{method.Name}{(method.HasGenericParameters ? $"``{method.GenericParameters.Count}" : string.Empty)}" +
    $"({string.Join(",", method.Parameters.Select(parameter => NameOf(parameter.ParameterType, arguments)))}) : " +
    NameOf(method.ReturnType, arguments);

// The member that an explicit implementation names. Its signature has the type parameters of the type that declares it.
string NameOfMember(MethodReference target, IReadOnlyList<string> arguments)
{
    var declaringArguments = ArgumentsOf(target.DeclaringType, arguments);
    return $"{NameWithArguments(target.DeclaringType.GetElementType().FullName, declaringArguments.ToList())}::" +
           SignatureOf(target, declaringArguments);
}

string NameOfMember(MethodDefinition method, TypeInstance owner) =>
    $"{NameOfInstance(owner)}::{SignatureOf(method, owner.Arguments)}";

// The two ends of a NuGet version range. An empty text is an open end.
sealed record VersionRange(string Lowest, bool IncludesLowest, string Highest, bool IncludesHighest);

// A range with no brackets is a lowest version, which it includes, with no highest version. An empty range has two open
// ends.
VersionRange VersionRangeOf(string range)
{
    var text = range.Trim();
    var isInterval = text.StartsWith("[", StringComparison.Ordinal) || text.StartsWith("(", StringComparison.Ordinal);
    var bounds = isInterval
        ? text.Substring(1, text.Length - 2).Split(',').Select(bound => bound.Trim()).ToArray()
        : new[] { text, string.Empty };
    if (bounds.Length > 2 || bounds.Any(bound => bound.Length > 0 && !IsSemVer(bound)))
    {
        throw new Exception($"The range '{range}' is not a range of SemVer 2.0.0 versions.");
    }

    return new VersionRange(
        Lowest: bounds[0],
        IncludesLowest: !isInterval || text[0] == '[',
        Highest: bounds.Length > 1 ? bounds[1] : bounds[0],
        IncludesHighest: isInterval && text[text.Length - 1] == ']');
}

// True when a NuGet version range includes a version.
bool RangeIncludes(string range, string version)
{
    var (lowest, includesLowest, _, _) = VersionRangeOf(range);
    var aboveLowest = lowest.Length == 0 || CompareSemVer(version, lowest) > (includesLowest ? -1 : 0);
    return aboveLowest && !IsPastRange(range, version);
}

// True when a version is past the highest version of a NuGet version range.
bool IsPastRange(string range, string version)
{
    var (_, _, highest, includesHighest) = VersionRangeOf(range);
    return highest.Length > 0 && CompareSemVer(version, highest) >= (includesHighest ? 1 : 0);
}

// The versions of a package on the feed, in lowercase. The list is empty when the feed has no version of the package.
async Task<List<string>> FeedVersionsOf(HttpClient client, Uri flatContainer, string id)
{
    var lowerId = id.ToLowerInvariant();
    if (flatContainer == null)
    {
        return FolderFeedFilesOf(lowerId).Select(file => file.Version).ToList();
    }

    using var response = await client.GetAsync(new Uri(flatContainer, $"{lowerId}/index.json"));
    if (response.StatusCode == HttpStatusCode.NotFound)
    {
        return new List<string>();
    }

    response.EnsureSuccessStatusCode();

    using var versions = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    return versions.RootElement.GetProperty("versions")
        .EnumerateArray()
        .Select(listed => listed.GetString().ToLowerInvariant())
        .ToList();
}

// The bytes of the package file of one version on the feed.
async Task<byte[]> FeedPackageOf(HttpClient client, Uri flatContainer, string id, string version)
{
    var lowerId = id.ToLowerInvariant();
    var lowerVersion = version.ToLowerInvariant();
    if (flatContainer == null)
    {
        return System.IO.File.ReadAllBytes(FolderFeedFilesOf(lowerId).First(file => file.Version == lowerVersion).Path);
    }

    var address = new Uri(flatContainer, $"{lowerId}/{lowerVersion}/{lowerId}.{lowerVersion}.nupkg");
    return await client.GetByteArrayAsync(address);
}

// The package files of a package in a folder feed, each with its version in lowercase. dotnet nuget push names a file
// with the ID and the version, and keeps their case. Thus, this compares with no case.
List<(string Path, string Version)> FolderFeedFilesOf(string lowerId) =>
    System.IO.Directory.EnumerateFiles(FeedFolder(), "*.nupkg")
        .Select(path => (Path: path, Name: System.IO.Path.GetFileNameWithoutExtension(path).ToLowerInvariant()))
        .Where(file => file.Name.StartsWith(lowerId + ".", StringComparison.Ordinal))
        .Select(file => (file.Path, Version: file.Name.Substring(lowerId.Length + 1)))
        .Where(file => IsSemVer(file.Version))
        .ToList();

// The public API of each package against the last release of that package. Verify-Binary-Compatibility reads only what
// the packages of this repository call. A user can call each public member, thus this check compares all of them. The
// comparison is that of the package validation of the .NET SDK, with its tool, Microsoft.DotNet.ApiCompat.Tool. It
// gives each break an ID such as CP0002, and the page in apiBreaksHeader explains each ID.
//
// The last release is the highest stable version on the feed that is not later than the next release of the package. On
// a maintenance branch it is thus the last version of that line. It is not a version in a project file, because then
// somebody must change it in each release.
//
// A break is not always a mistake. A major version has breaks, and SodaFlow.Functional 4.1.0 had one on purpose. Thus,
// src/ApiBreaks.txt records each break that a person accepted, for one version of one package. The check fails for each
// break that is not there. It also fails for a line whose break is gone. Thus, the file is the full list of what the
// upgrade guide must explain. A section has no effect after the release of its version.
//
// The check also reads names of parameters, because a C# call can name an argument. It does not see a new overload that
// makes a call ambiguous, a changed default value, or a change of behavior. It also does not see an attribute, a
// nullable annotation, or a type abbreviation of F#.
Task("Verify-Public-Api")
    .Description(
        "Fails when the public API of a package breaks a caller of its last release, and src/ApiBreaks.txt does not " +
        "record that break.")
    .IsDependentOn("Pack")
    .Does(async () =>
{
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    var recorded = RecordedApiBreaks();
    var comparisons = await ComparePublicApis();
    var releaseTag = ReleaseTag();
    var releasedPackageId = string.IsNullOrEmpty(releaseTag)
        ? null
        : PackageOfTag(releaseTag, PackagesByPrefix()).Id;

    var problems = new List<string>();
    var unexplained = new List<string>();
    var unexplainedInRelease = new List<string>();
    foreach (var comparison in comparisons.Where(comparison => comparison.LastRelease != null))
    {
        problems.AddRange(comparison.FrameworkDifferences.Select(difference => $"{comparison.Id}: {difference}"));

        var name = $"{comparison.Id} {comparison.NextRelease}";
        if (comparison.LastRelease == comparison.NextRelease)
        {
            // The next release is not known until the notes name it, thus a break has no section to go to.
            problems.AddRange(comparison.Breaks.Select(apiBreak =>
                $"{name} is released, and its notes have no section for a later version: {apiBreak.Text}"));
            continue;
        }

        var accepted = recorded
            .Where(section => section.Id == comparison.Id && section.Version == comparison.NextRelease)
            .SelectMany(section => section.Breaks)
            .ToDictionary(apiBreak => apiBreak.Text, StringComparer.Ordinal);
        var found = new HashSet<string>(comparison.Breaks.Select(apiBreak => apiBreak.Text), StringComparer.Ordinal);
        problems.AddRange(found
            .Where(text => !accepted.ContainsKey(text))
            .Select(text => $"{name} breaks {comparison.LastRelease}, and the file does not record it: {text}"));
        problems.AddRange(accepted.Keys
            .Where(text => !found.Contains(text))
            .Select(text => $"{name} does not break {comparison.LastRelease} as the file records: {text}"));

        var missing = BreaksThatTheGuideLeavesOut(
            comparison,
            accepted.Values.Where(apiBreak => found.Contains(apiBreak.Text)).ToList());
        (comparison.Id == releasedPackageId && !IsPrerelease(comparison.PackedVersion)
                ? unexplainedInRelease
                : unexplained)
            .AddRange(missing.Select(text => $"{name}: {text}"));
    }

    Information(
        "Compared {0} packages with their last release in {1:N1} s.",
        comparisons.Count,
        stopwatch.Elapsed.TotalSeconds);

    // Only a warning before the release, because the guide can come after the changes. The tag build of a stable
    // version fails.
    if (unexplained.Count > 0)
    {
        Warning(
            "The upgrade guide does not explain these breaks yet. The tag build of each stable version below fails " +
            "until it does:" + Environment.NewLine + Lines(unexplained));
    }

    var messages = new List<string>();
    if (problems.Count > 0)
    {
        messages.Add(
            $"The public API of these packages does not agree with {apiBreaksFile.Path}:" + Environment.NewLine +
            Lines(problems) + Environment.NewLine +
            "A break in a minor or a patch version is almost always a mistake: keep the old member, and mark it as " +
            "obsolete. For a break on purpose, run dotnet cake --target=Record-Api-Breaks --exclusive after a pack, " +
            "and commit the file that it writes. \"Breaks of the public API\" in CONTRIBUTING.md gives the rule.");
    }

    if (unexplainedInRelease.Count > 0)
    {
        messages.Add(
            "The upgrade guide does not explain these breaks of the version that this tag releases:" +
            Environment.NewLine + Lines(unexplainedInRelease) + Environment.NewLine +
            $"Explain each one in {upgradeGuide.Path}, or write at the end of its line in {apiBreaksFile.Path} the " +
            "text that covers it there, after \" -> \".");
    }

    if (messages.Count > 0)
    {
        throw new Exception(string.Join(Environment.NewLine, messages));
    }

    static string Lines(IEnumerable<string> texts) =>
        string.Join(Environment.NewLine, texts.Select(text => "  " + text));
});

Task("Record-Api-Breaks")
    .Description("Writes src/ApiBreaks.txt: each break of the public API since the last release of each package.")
    .IsDependentOn("Pack")
    .Does(async () =>
{
    var guideTexts = RecordedApiBreaks()
        .SelectMany(section => section.Breaks
            .Select(apiBreak => (Key: (section.Id, apiBreak.Text), apiBreak.GuideText)))
        .GroupBy(entry => entry.Key)
        .ToDictionary(group => group.Key, group => group.Last().GuideText);
    var sections = (await ComparePublicApis())
        .Where(comparison => comparison.Breaks.Count > 0 && comparison.LastRelease != comparison.NextRelease)
        .Select(comparison =>
            $"{comparison.Id} {comparison.NextRelease}\n" +
            string.Concat(comparison.Breaks.Select(apiBreak =>
                $"  {apiBreak.Text}" +
                (guideTexts.TryGetValue((comparison.Id, apiBreak.Text), out var guideText) && guideText != null
                    ? $" -> {guideText}"
                    : string.Empty) +
                "\n")))
        .ToList();

    if (sections.Count == 0)
    {
        System.IO.File.Delete(MakeAbsolute(apiBreaksFile).FullPath);
        Information("No package breaks its last release, thus there is no {0}.", apiBreaksFile.Path);
        return;
    }

    System.IO.File.WriteAllText(
        MakeAbsolute(apiBreaksFile).FullPath,
        apiBreaksHeader + string.Concat(sections.Select(section => "\n" + section)));
    Information("Wrote {0}, with the breaks of {1} package(s).", apiBreaksFile.Path, sections.Count);
});

const string apiBreaksHeader =
    "# Each break of the public API that the next release of a package has on purpose. Verify-Public-Api in\n" +
    "# build.cake reads this file, and Record-Api-Breaks writes it. This page explains the IDs:\n" +
    "# https://learn.microsoft.com/dotnet/fundamentals/package-validation/diagnostic-ids\n" +
    "# For a major version, the upgrade guide must contain the name of the type or the member, or the text\n" +
    "# after \" -> \" where a line has one.\n";

// A break. Text is the ID of the rule and the documentation ID of what broke. It also has the frameworks when the break
// is not in all of them. GuideText is the text to look for in the upgrade guide, or null for the name in Text.
sealed record ApiBreak(string Text, string GuideText);

// The breaks that src/ApiBreaks.txt records for one version of a package.
sealed record ApiBreakSection(string Id, string Version, List<ApiBreak> Breaks);

// A package of this build against its last release, which is null for a package with no stable version yet.
// FrameworkDifferences has the members that one framework of the package has and a framework that can take its place
// does not. Those need no last release, and no version can accept them.
sealed record ApiComparison(
    string Id,
    string PackedVersion,
    string NextRelease,
    string LastRelease,
    IReadOnlyList<ApiBreak> Breaks,
    IReadOnlyList<string> FrameworkDifferences);

List<ApiBreakSection> RecordedApiBreaks()
{
    var sections = new List<ApiBreakSection>();
    if (!FileExists(apiBreaksFile))
    {
        return sections;
    }

    foreach (var line in System.IO.File.ReadLines(MakeAbsolute(apiBreaksFile).FullPath)
                 .Select(line => line.TrimEnd())
                 .Where(line => line.Length > 0 && line[0] != '#'))
    {
        var heading = Regex.Match(line, @"^(\S+) (\S+)$");
        if (heading.Success)
        {
            sections.Add(new ApiBreakSection(heading.Groups[1].Value, heading.Groups[2].Value, new List<ApiBreak>()));
            continue;
        }

        var entry = Regex.Match(line, @"^  (\S+ \S+(?: in \S+)?)(?: -> (.+))?$");
        if (!entry.Success || sections.Count == 0)
        {
            throw new Exception(
                $"{apiBreaksFile.Path} has a line that is not a package with a version, or a break under one: {line}");
        }

        sections[sections.Count - 1].Breaks.Add(new ApiBreak(
            Text: entry.Groups[1].Value,
            GuideText: entry.Groups[2].Success ? entry.Groups[2].Value : null));
    }

    return sections;
}

async Task<List<ApiComparison>> ComparePublicApis()
{
    var comparisons = new List<ApiComparison>();
    var folder = System.IO.Directory.CreateTempSubdirectory("sodaflow-public-api-").FullName;
    try
    {
        using var client = new HttpClient();
        var flatContainer = await FlatContainerOf(client);
        foreach (var (id, project) in PackagesByPrefix().Values.OrderBy(package => package.Id, StringComparer.Ordinal))
        {
            var package = PackageFileOf(id);
            var packedVersion = NuspecValue(NuspecOf(package), "version");
            var nextRelease = NextReleaseOf(project, packedVersion);
            var lastRelease = (await FeedVersionsOf(client, flatContainer, id))
                .Where(version =>
                    IsSemVer(version) && !IsPrerelease(version) && CompareSemVer(version, nextRelease) <= 0)
                .OrderBy(version => version, Comparer<string>.Create(CompareSemVer))
                .LastOrDefault();
            if (lastRelease == null)
            {
                Information("{0}: {1} has no stable version to compare with {2}.", id, nugetSource, nextRelease);
                comparisons.Add(new ApiComparison(
                    id, packedVersion, nextRelease, null, Array.Empty<ApiBreak>(), Array.Empty<string>()));
                continue;
            }

            var image = await FeedPackageOf(client, flatContainer, id, lastRelease);
            var comparison = ComparePublicApi(
                id: id,
                package: package,
                packedVersion: packedVersion,
                nextRelease: nextRelease,
                lastRelease: lastRelease,
                lastReleaseImage: image,
                folder: folder);
            Information(
                "{0}: the next release is {1}. It has {2} break(s) of {3}.",
                id,
                nextRelease,
                comparison.Breaks.Count,
                lastRelease);
            comparisons.Add(comparison);
        }
    }
    finally
    {
        System.IO.Directory.Delete(folder, recursive: true);
    }

    return comparisons;
}

// Runs the tool on one package. The tool writes what it finds as a suppression file, which is its only output with the
// documentation IDs. It writes no file when it finds nothing. It then ends with 0 in both cases, thus another exit code
// is a failure of the tool.
ApiComparison ComparePublicApi(
    string id,
    FilePath package,
    string packedVersion,
    string nextRelease,
    string lastRelease,
    byte[] lastReleaseImage,
    string folder)
{
    var baseline = System.IO.Path.Combine(folder, $"{id}.{lastRelease}.nupkg");
    var output = System.IO.Path.Combine(folder, $"{id}.xml");
    System.IO.File.WriteAllBytes(baseline, lastReleaseImage);

    var exitCode = StartProcess(
        "dotnet",
        new ProcessSettings
        {
            Arguments = new ProcessArgumentBuilder()
                .Append("apicompat")
                .Append("package")
                .AppendQuoted(MakeAbsolute(package).FullPath)
                .Append("--baseline-package")
                .AppendQuoted(baseline)
                .Append("--enable-rule-cannot-change-parameter-name")
                .Append("--generate-suppression-file")
                .Append("--suppression-output-file")
                .AppendQuoted(output),
            RedirectStandardOutput = true,
        },
        out var lines);
    if (exitCode != 0)
    {
        throw new Exception(
            $"The comparison of {id} with {lastRelease} failed (exit {exitCode}):" + Environment.NewLine +
            string.Join(Environment.NewLine, lines));
    }

    using var archive = new ZipArchive(new System.IO.MemoryStream(lastReleaseImage), ZipArchiveMode.Read);
    var frameworkCount = LibraryAssembliesOf(archive).Select(assembly => assembly.Framework).Distinct().Count();

    // Left is lib/<framework>/<assembly> of the last release, or of this package for a difference between two of its
    // frameworks. A break of the package itself, such as a framework that it drops, has no Left.
    var findings = System.IO.File.Exists(output)
        ? XDocument.Load(output).Root.Elements("Suppression")
            .Select(element => (
                Text: $"{element.Element("DiagnosticId")?.Value} {element.Element("Target")?.Value}",
                Left: element.Element("Left")?.Value,
                Right: element.Element("Right")?.Value,
                IsBaseline: element.Element("IsBaselineSuppression")?.Value == "true"))
            .ToList()
        : new();
    var breaks = findings
        .Where(finding => finding.IsBaseline || finding.Left == null)
        .GroupBy(finding => finding.Text, StringComparer.Ordinal)
        .Select(group =>
        {
            var frameworks = group
                .Where(finding => finding.Left != null)
                .Select(finding => finding.Left.Split('/')[1])
                .Distinct()
                .OrderBy(framework => framework, StringComparer.Ordinal)
                .ToList();
            return group.Key + (frameworks.Count == 0 || frameworks.Count == frameworkCount
                ? string.Empty
                : $" in {string.Join(",", frameworks)}");
        })
        .OrderBy(text => text, StringComparer.Ordinal)
        .Select(text => new ApiBreak(Text: text, GuideText: null))
        .ToList();
    var differences = findings
        .Where(finding => !finding.IsBaseline && finding.Left != null)
        .Select(finding => $"{finding.Right} does not agree with {finding.Left}: {finding.Text}")
        .ToList();
    return new ApiComparison(id, packedVersion, nextRelease, lastRelease, breaks, differences);
}

// What the upgrade guide does not have for a new major version of a package. It must have a row that gives the version,
// and the name of each break. The guide explains the renamed parameters (CP0017) as one group, thus this does not look
// for them. A minor version has no guide, and its release notes explain a break.
List<string> BreaksThatTheGuideLeavesOut(ApiComparison comparison, IReadOnlyList<ApiBreak> breaks)
{
    var major = comparison.NextRelease.Split('.')[0];
    if (breaks.Count == 0 || comparison.LastRelease.Split('.')[0] == major)
    {
        return new List<string>();
    }

    var guide = System.IO.File.ReadAllText(MakeAbsolute(upgradeGuide).FullPath);
    var hasRow = guide.Split('\n')
        .Select(line => line.Split('|').Select(cell => cell.Trim()).ToList())
        .Any(cells => cells.Count == 4 && cells[1].Split(", ").Contains(comparison.Id) && cells[2] == $"{major}.0");
    if (!hasRow)
    {
        return new List<string> { $"{upgradeGuide.Path} has no row that moves this package to {major}.0." };
    }

    return breaks
        .Where(apiBreak => !apiBreak.Text.StartsWith("CP0017 ", StringComparison.Ordinal))
        .Select(apiBreak => (
            apiBreak.Text,
            Name: apiBreak.GuideText ?? NameInDocumentationId(apiBreak.Text.Split(' ')[1])))
        .Where(entry => !Regex.IsMatch(guide, $@"(?<!\w){Regex.Escape(entry.Name)}(?!\w)"))
        .Select(entry => $"the guide does not contain \"{entry.Name}\", for {entry.Text}")
        .ToList();
}

// The name that a user writes for a documentation ID. It is the type for a type and a constructor, and the member for
// each other member. It has no accessor prefix and no number of type parameters.
string NameInDocumentationId(string documentationId)
{
    var names = Regex.Replace(documentationId.Split('(', '$')[0], "`+[0-9]+(:.*)?", string.Empty)
        .Split(':', '.')
        .Where(name => name.Length > 0 && name != "#ctor" && name != "#cctor")
        .ToList();
    return Regex.Replace(names[names.Count - 1], "^(get|set|add|remove)_", string.Empty);
}

Task("Publish")
    .Description("Pushes the one package this build's tag names to nuget.org.")
    .IsDependentOn("Verify-Published-Dependencies")
    .Does(() =>
{
    // Publication needs a tag. Thus, each package has its own release schedule. The version does not
    // stop an untagged build: MinVerIgnoreHeight gives such a build the stable version of the last
    // tag, and each CI run uploads those packages as an artifact. Two things stop them. This target
    // pushes only in a tag build, and --skip-duplicate below ignores a version that nuget.org has.
    //
    // A tag build publishes exactly one package: the one its own tag names. A run sees the whole
    // artifacts directory, holding every package the solution produces, so pushing all of them from
    // every tag build made the publish order the order the builds happened to run in - which is not
    // something a release can control, and which let a package reach nuget.org before the
    // dependency it was built against.
    //
    // The "How to release" section of CONTRIBUTING.md gives the order of the tags and the steps of a
    // release. Verify-Release-Order and Verify-Published-Dependencies stop a tag that is out of order.
    //
    // GitHub Actions is the only place this pushes from, and the only CI there is. AppVeyor
    // published until the main build moved, and stopped in the same commit that gave the workflow
    // its publish step, so no commit ever had both able to push one tag.
    //
    // --tag rehearses a release on a machine. It stands in for the tag that GitHub Actions builds, and
    // the push goes to the folder that --nuget-source names. A rehearsal refuses a URL, because from a
    // machine a push to nuget.org is a real release. A folder needs no key.
    var tag = ReleaseTag();
    if (string.IsNullOrEmpty(tag))
    {
        Information("Not a tag build, and no --tag was given - skipping NuGet push.");
        return;
    }

    if (!IsTagBuild() && FeedUrl() != null)
    {
        throw new Exception(
            $"--tag rehearses a release, and a rehearsal pushes only to a folder, not to {nugetSource}. " +
            "Give --nuget-source=<folder>. A release pushes its tag, and GitHub Actions publishes it.");
    }

    // Read from the environment, and deliberately incurious about where it came from. Nothing here
    // stores a key: the workflow trades this run's OIDC token with nuget.org for one that expires
    // shortly afterwards - trusted publishing - and hands it to this task the same way a stored
    // secret used to be handed over. That is why moving off a stored key changed nothing here.
    //
    // Thrown rather than skipped, unlike every other missing-credential check here. Those guard
    // work that is worth doing anyway; this one guards the release itself, and a tag build that
    // quietly published nothing is the failure that is hardest to notice - the tag exists, the run
    // is green, and only nuget.org disagrees.
    var apiKey = EnvironmentVariable("NUGET_API_KEY");
    if (IsTagBuild() && string.IsNullOrEmpty(apiKey))
    {
        throw new Exception(
            "NUGET_API_KEY is not set. It is minted by the NuGet login step in "
            + ".github/workflows/build.yml, which exchanges this run's OIDC token for a short-lived "
            + "key. An empty value means that exchange did not happen or was refused - check that a "
            + "trusted publishing policy for this repository and workflow exists on nuget.org under "
            + "the jam40jeff account, which owns the packages.");
    }

    // Verify-Release-Order already failed for a tag that names no package or more than one, and its
    // failure skips the publish job. Checked again, so that this target alone never pushes the wrong
    // package or quietly pushes none.
    var packages = PackagesByPrefix();
    var (packageId, _) = PackageOfTag(tag, packages);
    Information("Tag '{0}' releases {1}.", tag, packageId);

    var package = PackageFileOf(packageId);

    // Before the push, and not only when the GitHub Release is made: a version that is on nuget.org
    // stays there.
    VerifyPackageHasVersionOfTag(tag, packages.Keys, packageId, package);
    Information("Pushing {0} to {1}", package.GetFilename(), nugetSource);

    // --skip-duplicate means re-running a build over an already published version is a no-op rather
    // than a failure, so re-running a tag build does not fail on the package it already pushed.
    DotNetNuGetPush(
        package.FullPath,
        new DotNetNuGetPushSettings
        {
            ApiKey = string.IsNullOrEmpty(apiKey) ? null : apiKey,
            Source = nugetSource,
            SkipDuplicate = true,
        });
});

// A GitHub Release for each release tag. The publish job makes the release of its tag after the push to
// nuget.org. Backfill-GitHub-Releases makes the releases of the earlier tags.
//
// The release that GitHub marks "Latest" is the newest stable release of the SodaFlow package. The 13
// packages release on their own schedules. Thus, the newest release is often a core package or an add-on
// that few readers look for. SodaFlow is the package that the getting-started page installs, and the
// package that most readers want to see. The task marks no other release.
//
// A stable release of SodaFlow takes the mark only when its version is higher than the version of the
// release that has the mark now. Thus, a patch of an earlier major does not take the mark from a later
// major. See TakesLatest.
const string LatestReleasePackageId = "SodaFlow";

// The title, the text, and the kind of one GitHub Release.
sealed record GitHubReleasePlan(string Tag, string Title, string Notes, bool Prerelease, bool Latest);

// The nuspec of a package file.
XDocument NuspecOf(FilePath package)
{
    using var archive = ZipFile.OpenRead(package.FullPath);
    return NuspecOf(archive);
}

// The nuspec of a package that is open as an archive.
XDocument NuspecOf(ZipArchive archive)
{
    var nuspec = archive.Entries.Single(entry =>
        !entry.FullName.Contains('/') && entry.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));

    using var stream = nuspec.Open();
    return XDocument.Load(stream);
}

// The value of a metadata element of a nuspec, such as version or releaseNotes. The nuspec has a
// namespace, thus the match is on the local name.
string NuspecValue(XDocument nuspec, string name) =>
    nuspec.Descendants().FirstOrDefault(element => element.Name.LocalName == name)?.Value
    ?? throw new Exception($"The nuspec has no {name} element.");

// The section of one version in a PackageReleaseNotes.md file, or null when the file has no such section.
// The rule is the rule of the pack in src/Directory.Build.props. A section starts at a line that holds
// only its version. It stops before the next such line. The text starts with the line of the version, as
// the notes in a package do.
string NotesSectionOf(FilePath notesFile, string version)
{
    var lines = System.IO.File.ReadAllText(notesFile.FullPath).Replace("\r\n", "\n").Split('\n');
    var isVersionLine = new Regex(@"^[0-9]+\.[0-9]+\.[0-9]+[ \t]*$");

    var start = Array.FindIndex(lines, line => line.TrimEnd() == version);
    if (start < 0)
    {
        return null;
    }

    var end = Array.FindIndex(lines, start + 1, line => isVersionLine.IsMatch(line));
    return string.Join("\n", lines.Skip(start).Take((end < 0 ? lines.Length : end) - start)).TrimEnd();
}

// True when a version has a prerelease label, such as 4.0.0-rc.1.
bool IsPrerelease(string version) => version.Split('+')[0].Contains('-');

// Runs gh, and gives its exit code and its output. gh takes the repository from GH_REPO, or else from
// the remote of the checkout, and the token from GH_TOKEN, or else from its own login. The calls go to
// the REST API of GitHub through gh api, and {owner}/{repo} in a path is the repository that gh takes.
(int ExitCode, string Output) Gh(ProcessArgumentBuilder arguments)
{
    var exitCode = StartProcess(
        "gh",
        new ProcessSettings
        {
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        },
        out var output,
        out var error);

    return (exitCode, string.Join(Environment.NewLine, output.Concat(error)));
}

// True when a GET of a path of the REST API finds what it names, and false for HTTP 404. Each other
// failure throws, thus a failure of the login does not look like a missing release or tag.
bool GitHubHas(string path)
{
    var (exitCode, output) = Gh(new ProcessArgumentBuilder().Append("api").AppendQuoted(path));
    if (exitCode == 0)
    {
        return true;
    }

    if (output.Contains("(HTTP 404)", StringComparison.Ordinal))
    {
        return false;
    }

    throw new Exception($"gh api {path} failed with exit code {exitCode}:{Environment.NewLine}{output}");
}

bool GitHubReleaseExists(string tag) => GitHubHas($"repos/{{owner}}/{{repo}}/releases/tags/{tag}");

// Makes the release of a plan. The tag must already be on GitHub. For a tag that is not there, the API
// makes a new tag on the default branch. That tag can name the wrong commit. The text goes through a
// file, because a command line has a limit on its length.
void CreateGitHubRelease(GitHubReleasePlan plan)
{
    if (!GitHubHas($"repos/{{owner}}/{{repo}}/git/ref/tags/{plan.Tag}"))
    {
        throw new Exception($"Tag '{plan.Tag}' is not on GitHub, thus its release is not made.");
    }

    var notesFile = System.IO.Path.GetTempFileName();
    try
    {
        System.IO.File.WriteAllText(notesFile, plan.Notes + "\n");

        // -f sends a value as a string, and -F converts true and false to JSON booleans. make_latest is a
        // string in the API, and prerelease is a boolean. -F with @ reads the value of body from the file.
        var (exitCode, output) = Gh(new ProcessArgumentBuilder()
            .Append("api").Append("--method").Append("POST").AppendQuoted("repos/{owner}/{repo}/releases")
            .Append("-f").AppendQuoted($"tag_name={plan.Tag}")
            .Append("-f").AppendQuoted($"name={plan.Title}")
            .Append("-F").AppendQuoted($"body=@{notesFile}")
            .Append("-F").Append(plan.Prerelease ? "prerelease=true" : "prerelease=false")
            .Append("-f").Append(plan.Latest ? "make_latest=true" : "make_latest=false")
            .Append("--silent"));
        if (exitCode != 0)
        {
            throw new Exception(
                $"The release of tag '{plan.Tag}' was not made. gh api exited with {exitCode}:" +
                Environment.NewLine + output);
        }
    }
    finally
    {
        System.IO.File.Delete(notesFile);
    }
}

// The tag of the release that GitHub marks "Latest" now, or null when no release has the mark. GitHub
// answers 404 when no release has the mark. Each other failure throws, as the other reads do.
//
// A rehearsal can give --current-latest=<tag>, or --current-latest=none, in place of the read. Thus, a
// rehearsal can show the plan against a state that GitHub does not have. A tag build always reads GitHub.
string CurrentLatestTag()
{
    if (!IsTagBuild() && HasArgument("current-latest"))
    {
        var given = Argument<string>("current-latest");
        return given == "none" ? null : given;
    }

    var path = "repos/{owner}/{repo}/releases/latest";
    var (exitCode, output) = Gh(
        new ProcessArgumentBuilder().Append("api").AppendQuoted(path).Append("--jq").AppendQuoted(".tag_name"));
    if (exitCode == 0)
    {
        return output.Trim();
    }

    if (output.Contains("(HTTP 404)", StringComparison.Ordinal))
    {
        return null;
    }

    throw new Exception($"gh api {path} failed with exit code {exitCode}:{Environment.NewLine}{output}");
}

// True when a stable release of SodaFlow takes the mark "Latest" from the release that has it now. That is
// so when no release has the mark, or when this version is higher than the version of that release.
//
// The mark can be on a release of a different package, because a person can move it by hand. Then the
// release of SodaFlow takes the mark, because the rule is that the mark is on SodaFlow.
bool TakesLatest(string version, string currentLatestTag, string prefix)
{
    if (currentLatestTag == null || !IsTagOf(currentLatestTag, prefix))
    {
        return true;
    }

    return Version.Parse(version) > Version.Parse(currentLatestTag.Substring(prefix.Length));
}

void WritePlan(GitHubReleasePlan plan) =>
    Information(
        "{0}: \"{1}\", {2}{3}, {4} characters of notes",
        plan.Tag,
        plan.Title,
        plan.Prerelease ? "prerelease" : "release",
        plan.Latest ? ", marked Latest" : string.Empty,
        plan.Notes.Length);

// The release of the tag of this tag build, after Publish pushed its package. The text is the
// releaseNotes of the nuspec in the package that Publish pushed, thus the release and the package
// cannot have different notes. A run again finds the release, and does not fail.
//
// Only a tag build makes the release. With --tag on a machine, this task shows the plan of the release
// and makes nothing, as Publish pushes only to a folder there.
Task("Create-GitHub-Release")
    .Description("Makes the GitHub Release of the tag that this build publishes, from the notes in its package.")
    .Does(() =>
{
    var tag = ReleaseTag();
    if (string.IsNullOrEmpty(tag))
    {
        Information("Not a tag build, and no --tag was given - no release to make.");
        return;
    }

    var packages = PackagesByPrefix();
    var (packageId, _) = PackageOfTag(tag, packages);
    var prefix = PrefixesOf(tag, packages.Keys).Single();
    var package = PackageFileOf(packageId);

    // The version of the tag and the version of the package must agree, or the release names a version
    // that its text does not describe. Publish made the same check before its push. This task also runs
    // alone, thus it checks again.
    VerifyPackageHasVersionOfTag(tag, packages.Keys, packageId, package);

    var nuspec = NuspecOf(package);
    var version = NuspecValue(nuspec, "version");

    if (IsTagBuild())
    {
        if (string.IsNullOrEmpty(EnvironmentVariable("GH_TOKEN")))
        {
            throw new Exception(
                "GH_TOKEN is not set. The Create GitHub Release step in .github/workflows/build.yml gives it " +
                "the token of the run, which needs contents: write.");
        }

        if (GitHubReleaseExists(tag))
        {
            Information("The release of tag '{0}' is already on GitHub - nothing to make.", tag);
            return;
        }
    }

    // Only a stable release of SodaFlow can take the mark. Thus, only such a release reads the mark now.
    var prerelease = IsPrerelease(version);
    var latest = packageId == LatestReleasePackageId &&
                 !prerelease &&
                 TakesLatest(version, CurrentLatestTag(), prefix);

    var plan = new GitHubReleasePlan(
        Tag: tag,
        Title: $"{packageId} {version}",
        Notes: NuspecValue(nuspec, "releaseNotes").Replace("\r\n", "\n").Trim(),
        Prerelease: prerelease,
        Latest: latest);

    if (!IsTagBuild())
    {
        Information("--tag rehearses a release, and a rehearsal makes no GitHub Release. The plan:");
        WritePlan(plan);
        return;
    }

    WritePlan(plan);
    CreateGitHubRelease(plan);
    Information("Made the release of tag '{0}'.", tag);
});

// The releases of the tags that are on GitHub from before the publish job made releases. The owner runs
// it one time, on a machine with gh logged in. It lists the plan of each release and makes nothing.
// With --create=true, it makes the releases. The "How to release" section of CONTRIBUTING.md gives the
// commands.
//
// The text of each release is the section of its version in the PackageReleaseNotes.md of its package.
// The task reads the file in this checkout, with the rule of the pack. The task lists a tag whose version
// has no section, and gives it no release, because an empty release says less than no release.
//
// The task makes the releases in the order of the dates of their tags. Thus, the list of releases on
// GitHub shows them in the order of the tags. The task marks the newest stable release of SodaFlow as
// Latest, and makes it last, as the publish job does for a new release.
Task("Backfill-GitHub-Releases")
    .Description("Lists, or with --create=true makes, the GitHub Releases of the release tags on the remote.")
    .Does(() =>
{
    var create = Argument("create", false);
    var remote = Argument("remote", "origin");

    // The tags on the remote, because a release attaches to a tag there.
    var exitCode = StartProcess(
        "git",
        new ProcessSettings
        {
            Arguments = new ProcessArgumentBuilder().Append("ls-remote").Append("--tags").AppendQuoted(remote),
            RedirectStandardOutput = true,
        },
        out var refs);
    if (exitCode != 0)
    {
        throw new Exception($"git ls-remote --tags {remote} failed with exit code {exitCode}.");
    }

    var remoteTags = refs
        .Select(line => line.Split('\t').Last())
        .Where(name =>
            name.StartsWith("refs/tags/", StringComparison.Ordinal) && !name.EndsWith("^{}", StringComparison.Ordinal))
        .Select(name => name.Substring("refs/tags/".Length))
        .ToHashSet(StringComparer.Ordinal);

    // The local tags give the dates. A tag that is on the remote and not here stops the run, because its
    // place in the order is not known.
    exitCode = StartProcess(
        "git",
        new ProcessSettings
        {
            Arguments = new ProcessArgumentBuilder()
                .Append("for-each-ref").Append("refs/tags")
                .Append("--sort=creatordate").Append("--format=%(refname:short)"),
            RedirectStandardOutput = true,
        },
        out var localTags);
    if (exitCode != 0)
    {
        throw new Exception($"git for-each-ref failed with exit code {exitCode}.");
    }

    var ordered = localTags.Where(remoteTags.Contains).ToList();
    var notFetched = remoteTags.Except(ordered).OrderBy(tag => tag, StringComparer.Ordinal).ToList();
    if (notFetched.Count > 0)
    {
        throw new Exception(
            $"These tags are on {remote} and not in this clone: {string.Join(", ", notFetched)}. " +
            $"Run git fetch --tags {remote}, and run this again.");
    }

    var packages = PackagesByPrefix();
    var plans = new List<GitHubReleasePlan>();
    var noPackage = new List<string>();
    var noSection = new List<string>();
    foreach (var tag in ordered)
    {
        var prefixes = PrefixesOf(tag, packages.Keys);
        if (prefixes.Count != 1)
        {
            noPackage.Add(tag);
            continue;
        }

        var (packageId, project) = packages[prefixes[0]];
        var version = tag.Substring(prefixes[0].Length);
        var notes = NotesSectionOf(project.GetDirectory().CombineWithFilePath("PackageReleaseNotes.md"), version);
        if (notes == null)
        {
            noSection.Add(tag);
            continue;
        }

        plans.Add(new GitHubReleasePlan(tag, $"{packageId} {version}", notes, IsPrerelease(version), Latest: false));
    }

    // The newest stable release of SodaFlow gets the mark Latest, and goes last.
    var latest = plans
        .Where(plan =>
            plan.Title.StartsWith(LatestReleasePackageId + " ", StringComparison.Ordinal) && !plan.Prerelease)
        .OrderByDescending(plan => Version.Parse(plan.Title.Substring(LatestReleasePackageId.Length + 1)))
        .FirstOrDefault();
    if (latest != null)
    {
        plans.Remove(latest);
        plans.Add(latest with { Latest = true });
    }

    foreach (var plan in plans)
    {
        WritePlan(plan);
    }

    foreach (var tag in noPackage)
    {
        Warning("{0}: names no package of this repository - no release.", tag);
    }

    foreach (var tag in noSection)
    {
        Warning("{0}: the notes of its package have no section for its version - no release.", tag);
    }

    Information(
        "{0} tags on {1}: {2} releases to make, {3} of them prereleases; {4} tags with no section; " +
        "{5} tags that name no package.",
        ordered.Count,
        remote,
        plans.Count,
        plans.Count(plan => plan.Prerelease),
        noSection.Count,
        noPackage.Count);

    if (!create)
    {
        Information("Nothing was made. Give --create=true to make the releases above.");
        return;
    }

    var latestPrefix = packages.Single(package => package.Value.Id == LatestReleasePackageId).Key;
    var made = 0;
    foreach (var plan in plans)
    {
        if (GitHubReleaseExists(plan.Tag))
        {
            Information("{0}: already on GitHub - skipped.", plan.Tag);
            continue;
        }

        // The publish job can have made a later release of SodaFlow before this run. That release keeps
        // the mark.
        var takesLatest = plan.Latest &&
                          TakesLatest(plan.Tag.Substring(latestPrefix.Length), CurrentLatestTag(), latestPrefix);
        CreateGitHubRelease(plan with { Latest = takesLatest });
        made++;
        Information("{0}: made.", plan.Tag);
    }

    Information("Made {0} releases.", made);
});

// Inspect-Code depends on Build, which is the truth, rather than being chained behind Pack the way
// the rest of these are. It is listed second here so that a default run still packs first: the
// inspection fails the build, and leaving the packages and the coverage from the run behind is
// worth more than failing a few seconds earlier.
//
// Verify-Binary-Compatibility depends on Pack, thus it comes first and the packages come with it. It reads the
// published packages from the feed, as CI does after its Pack step.
Task("Default")
    .Description(
        "Restore, build, test, pack, check the packages against the published ones, test the Debug checks, test " +
        "again with coverage, and inspect.")
    .IsDependentOn("Verify-Binary-Compatibility")
    .IsDependentOn("Test-Debug-Checks")
    .IsDependentOn("Test-Coverage")
    .IsDependentOn("Verify-Public-Api")
    .IsDependentOn("Inspect-Code");

RunTarget(target);
