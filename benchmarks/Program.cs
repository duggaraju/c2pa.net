// Copyright (c) All Contributors. All Rights Reserved. Licensed under the MIT License (MIT). See License.md in the repository root for more information.

using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

var config = DefaultConfig.Instance
    .AddDiagnoser(MemoryDiagnoser.Default)
    .AddExporter(JsonExporter.Full)
    .WithArtifactsPath(Path.Combine(Environment.CurrentDirectory, "artifacts", "benchmarks"));

string[] informationalOptions = ["--list", "--info", "--help", "-h", "-?", "--version"];
var summaries = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config).ToArray();
var failures = GetFailures(summaries).ToList();
if (summaries.Length == 0 && !args.Any(arg => informationalOptions.Contains(arg, StringComparer.OrdinalIgnoreCase)))
    failures.Add("No benchmarks ran. Check the --filter, --anyCategories or --allCategories arguments.");

foreach (var failure in failures)
    Console.Error.WriteLine($"Benchmark failure: {failure}");

return failures.Count == 0 ? 0 : 1;

// BenchmarkDotNet records build, validation and run failures in the summary instead of failing the process.
static IEnumerable<string> GetFailures(IEnumerable<Summary> summaries)
{
    foreach (var summary in summaries)
    {
        foreach (var error in summary.ValidationErrors.Where(error => error.IsCritical))
            yield return error.Message;

        var reported = summary.Reports.Select(report => report.BenchmarkCase).ToHashSet();
        foreach (var benchmark in summary.BenchmarksCases.Where(benchmark => !reported.Contains(benchmark)))
            yield return $"{benchmark.DisplayInfo} has no report.";

        foreach (var report in summary.Reports)
        {
            if (!report.BuildResult.IsBuildSuccess)
                yield return $"{report.BenchmarkCase.DisplayInfo} failed to build: {report.BuildResult.ErrorMessage}";
            else if (!report.Success || report.ResultStatistics is null)
                yield return $"{report.BenchmarkCase.DisplayInfo} failed to run.";
        }
    }
}