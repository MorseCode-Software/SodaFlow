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

    public void Line(string line)
    {
        Console.WriteLine(line);
        this.text.AppendLine(line);
    }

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

    public void Write(string path, string head)
    {
        StringBuilder summary = new();
        summary.AppendLine($"ListProbe {head}");
        summary.AppendLine(DateTime.UtcNow.ToString("u", CultureInfo.InvariantCulture));
        summary.AppendLine($"passed {this.Passed}, failed {this.Failed}");

        foreach (string failure in this.Failures)
        {
            summary.AppendLine("FAILED " + failure);
        }

        summary.AppendLine();
        summary.Append(this.text);
        File.WriteAllText(path, summary.ToString());
    }
}
