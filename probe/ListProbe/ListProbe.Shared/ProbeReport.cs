using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ListProbe;

/// <summary>The lines of the run, and the count of the checks that failed.</summary>
public sealed class ProbeReport
{
    private readonly StringBuilder text = new();

    public int Passed { get; private set; }

    public int Failed { get; private set; }

    public List<string> Failures { get; } = [];

    /// <summary>The line that says which check groups run. The summary gives it after the counts.</summary>
    public string? Groups { get; set; }

    public void Line(string line)
    {
        lock (this.text)
        {
            Console.WriteLine(line);
            this.text.AppendLine(line);
        }
    }

    /// <summary>A line of a control, which counts toward no result.</summary>
    public void Control(string name, string? wouldFail, string numbers) =>
        this.Line($"{(name.Contains(" Keep ") ? "KEEP" : "CONTROL")} {name}: {(wouldFail == null ? "as the left side expects" : wouldFail)} | {numbers}");

    public void Result(string name, string? failure, string numbers)
    {
        if (failure == null)
        {
            this.Passed++;
            this.Line($"PASS {name}: {numbers}");

            return;
        }

        this.Failed++;
        this.Failures.Add($"{name}: {failure}");
        this.Line($"FAIL {name}: {failure} | {numbers}");
    }

    public void Write(string path, string head, string? last = null)
    {
        StringBuilder summary = new();
        summary.AppendLine($"ListProbe {head}");
        summary.AppendLine(DateTime.UtcNow.ToString("u", CultureInfo.InvariantCulture));
        summary.AppendLine($"passed {this.Passed}, failed {this.Failed}");

        if (this.Groups != null)
        {
            summary.AppendLine(this.Groups);
        }

        foreach (string failure in this.Failures)
        {
            summary.AppendLine("FAILED " + failure);
        }

        if (last != null)
        {
            summary.AppendLine(last);
        }

        summary.AppendLine();

        lock (this.text)
        {
            summary.Append(this.text);
        }

        File.WriteAllText(path, summary.ToString());
    }
}
