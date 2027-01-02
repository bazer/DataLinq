using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DataLinq.Benchmark;
using DataLinq.Diagnostics;

namespace DataLinq.Tests.Unit;

public sealed class StartupTelemetryTests
{
    [Test, NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task StartupFetch_WritesLiveCountersAndReleasesProvider(bool allocationRegression)
    {
        const string runId = "DATALINQ_BENCHMARK_RUN_ID";
        const string results = "DATALINQ_BENCHMARK_RESULTS_DIR";
        var previousRun = Environment.GetEnvironmentVariable(runId);
        var previousResults = Environment.GetEnvironmentVariable(results);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            Environment.SetEnvironmentVariable(runId, "startup-test");
            Environment.SetEnvironmentVariable(results, directory.FullName);
            if (allocationRegression)
            {
                using var benchmark = new AllocationRegressionBenchmarks();
                benchmark.GlobalSetup();
                benchmark.StartupPrimaryKeyFetch();
            }
            else
            {
                using var benchmark = new EmployeesBenchmarks();
                benchmark.GlobalSetup();
                benchmark.StartupPrimaryKeyFetch();
            }

            var path = Directory.GetFiles(directory.FullName, "*-telemetry.json").Single();
            using var receipt = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            foreach (var counter in new[] { "EntityQueriesPerOperation", "ReaderExecutionsPerOperation",
                "DatabaseRowsPerOperation", "MaterializationsPerOperation" })
                await Assert.That(receipt.RootElement.GetProperty(counter).GetDouble()).IsGreaterThan(0d);

            await Assert.That(DataLinqMetrics.Snapshot().Providers).IsEmpty();
        }
        finally
        {
            Environment.SetEnvironmentVariable(runId, previousRun);
            Environment.SetEnvironmentVariable(results, previousResults);
            directory.Delete(recursive: true);
        }
    }
}
