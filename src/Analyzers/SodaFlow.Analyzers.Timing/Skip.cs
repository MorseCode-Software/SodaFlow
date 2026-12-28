using System;

namespace SodaFlow.Analyzers.Timing;

/// <summary>A workload that a round did not time, with the reason.</summary>
/// <param name="Workload">The name of the workload.</param>
/// <param name="Reason">The reason, as sentences for a person.</param>
internal sealed record Skip(string Workload, string Reason)
{
    /// <summary>The first line of a file of skips.</summary>
    public const string Header = "workload\treason";

    /// <summary>The text of the skip in the output and in the summary.</summary>
    public string Text => $"Skipped: {this.Workload}. {this.Reason}";

    /// <summary>Reads a skip from a line that <see cref="ToLine" /> wrote.</summary>
    /// <param name="line">The line.</param>
    /// <returns>The skip.</returns>
    public static Skip Parse(string line) =>
        line.Split('\t') switch
        {
            [var workload, var reason] => new Skip(Workload: workload, Reason: reason),
            _ => throw new FormatException($"A line of skips must have two fields: {line}")
        };

    /// <summary>Writes the skip as one line, with a tab between the fields.</summary>
    /// <returns>The line.</returns>
    public string ToLine() => string.Join(separator: '\t', this.Workload, this.Reason);
}
