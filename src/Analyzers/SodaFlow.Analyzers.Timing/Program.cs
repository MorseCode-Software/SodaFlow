using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SodaFlow.Analyzers.Timing;

/// <summary>
///     Times the loop analyzer of two commits. The target Time-Analyzer of
///     build.cake runs the command "measure" for each round in a new process, and
///     then the command "compare". The command "compare" can read the rounds of
///     more than one job, with one "--results" for each job. Before the rounds,
///     the target runs the command "skipped-projects" and restores each project
///     that it writes.
/// </summary>
file static class Program
{
    private static async Task<int> Main(string[] arguments)
    {
        Arguments options = Arguments.Parse([.. arguments.Skip(1)]);

        return arguments.FirstOrDefault() switch
        {
            "measure" => await Measure(options).ConfigureAwait(false),
            "compare" => Compare(options),
            "skipped-projects" => SkippedProjects(options),
            _ => throw new ArgumentException(
                "The first argument must be \"measure\", \"compare\", or \"skipped-projects\".")
        };
    }

    private static async Task<int> Measure(Arguments options)
    {
        ImmutableArray<(string Name, string Path)> sides =
        [
            .. options.All("side")
                .Select(static side =>
                    side.Split(separator: '=', count: 2) switch
                    {
                        [var name, var path] => (Name: name, Path: path),
                        _ => throw new ArgumentException($"A side must be name=path: {side}")
                    })
        ];

        RoundResult result =
            await Measurement.Run(
                    sides: sides,
                    repository: options.One("repository"),
                    references: options.One("references"),
                    round: options.Integer("round"),
                    warmUp: options.Integer("warm-up"),
                    runs: options.Integer("runs"))
                .ConfigureAwait(false);

        await File.WriteAllLinesAsync(
                path: options.One("output"),
                contents: [Sample.Header, .. result.Samples.Select(static sample => sample.ToLine())])
            .ConfigureAwait(false);

        // The file is there also when the round skips no workload. Thus, each round file has a file of
        // skips next to it.
        await File.WriteAllLinesAsync(
                path: options.One("skipped"),
                contents: [Skip.Header, .. result.Skips.Select(static skip => skip.ToLine())])
            .ConfigureAwait(false);

        return 0;
    }

    // Each project of a workload that the timing skips. The target restores them, because the check
    // of a skipped workload compiles it against the packages that its projects pin.
    private static int SkippedProjects(Arguments options)
    {
        string repository = options.One("repository");

        foreach (string project in Workload.All
                     .Where(workload => !workload.PackagesBehind(repository).IsEmpty)
                     .SelectMany(workload => workload.ProjectFiles(repository)))
        {
            Console.WriteLine(project);
        }

        return 0;
    }

    private static int Compare(Arguments options)
    {
        // Each folder has the round files of one job.
        ImmutableArray<Job> jobs =
        [
            .. options.All("results")
                .Select(static folder =>
                    new Job(
                        Name: folder,
                        Samples:
                        [
                            .. Directory.GetFiles(path: folder, searchPattern: "*.tsv")
                                .Order(StringComparer.Ordinal)
                                .SelectMany(static file => File.ReadLines(file).Skip(1))
                                .Select(Sample.Parse)
                        ],
                        Skips:
                        [
                            .. Directory.GetFiles(path: folder, searchPattern: "*.skipped")
                                .Order(StringComparer.Ordinal)
                                .SelectMany(static file => File.ReadLines(file).Skip(1))
                                .Select(Skip.Parse)
                                .Distinct()
                        ]))
        ];

        if (jobs.IsEmpty)
        {
            throw new ArgumentException("The option --results is necessary.");
        }

        double thresholdPercent = options.Number("threshold-percent");
        double floorMilliseconds = options.Number("floor-ms");

        // First, because it fails when the jobs do not agree on a skip.
        ImmutableArray<Skip> skips = Comparison.Skipped(jobs);

        ImmutableArray<WorkloadResult> results =
            Comparison.Compare(
                jobs: jobs,
                thresholdPercent: thresholdPercent,
                floorMilliseconds: floorMilliseconds);

        string report =
            Comparison.Report(
                results: results,
                skips: skips,
                thresholdPercent: thresholdPercent,
                floorMilliseconds: floorMilliseconds);

        File.WriteAllText(path: options.One("summary"), contents: report);
        Console.WriteLine(report);

        return results.Any(static result => result.Verdict.Fails) ? 1 : 0;
    }
}
