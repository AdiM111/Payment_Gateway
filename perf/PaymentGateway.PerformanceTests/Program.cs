using System.Text.Json;
using PaymentGateway.PerformanceTests.Harness;
using PaymentGateway.PerformanceTests.Models;
using PaymentGateway.PerformanceTests.Scenarios;

var repoRoot = ResolveRepoRoot();
var configPath = Path.Combine(AppContext.BaseDirectory, "perfconfig.json");
if (!File.Exists(configPath))
{
    configPath = Path.Combine(repoRoot, "perf", "PaymentGateway.PerformanceTests", "perfconfig.json");
}

var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
var config = JsonSerializer.Deserialize<PerfConfig>(File.ReadAllText(configPath), jsonOptions) ?? new PerfConfig();

var profile = GetArgValue(args, "--profile") ?? "all";
var label = GetArgValue(args, "--label") ?? "run";
var reportFile = GetArgValue(args, "--output") ?? Path.Combine(repoRoot, config.ReportOutputDirectory, $"{label}-report.json");

var overrideConcur = GetArgInt(args, "--concurrency");
if (overrideConcur.HasValue)
{
    config.Levels.LoadVirtualUsers = overrideConcur.Value;
    config.Levels.EnduranceVirtualUsers = overrideConcur.Value;
}

var overrideDuration = GetArgInt(args, "--duration-sec");
if (overrideDuration.HasValue)
{
    config.Levels.BaselineDurationSeconds = overrideDuration.Value;
    config.Levels.LoadDurationSeconds = overrideDuration.Value;
    config.Levels.EnduranceDurationSeconds = overrideDuration.Value;
}

var outputDir = Path.GetDirectoryName(reportFile)!;
Directory.CreateDirectory(outputDir);

var startedAt = DateTimeOffset.UtcNow;
Console.WriteLine($"=== PaymentGateway Performance & Load Test Suite (profile={profile}, label={label}) ===");

await using var host = new PerfEnvironmentHost(config, repoRoot);
Console.WriteLine("Provisioning isolated ephemeral SQL Server test DB and starting PaymentGateway.API (Release)...");
await host.InitializeAsync(relaxRateLimitsForThroughputTests: true);
Console.WriteLine($"API ready at {host.State.BaseUrl} against isolated DB {host.State.DatabaseName}.");

await host.ResetSqlQueryPlanStatsAsync();

var nbomberFolder = Path.Combine(outputDir, $"nbomber-{label}");
var (scenarioMetrics, endurance, recovery) = await ApiLoadScenarios.RunSuiteAsync(
    host,
    config,
    profile,
    nbomberFolder,
    CancellationToken.None);

Console.WriteLine("Running isolated Background Worker throughput benchmarks...");
var workerMetrics = await WorkerBenchmarks.RunAllAsync(
    host.State.ConnectionString,
    repoRoot,
    Convert.ToBase64String(new byte[32]),
    host.State.MockWebhookSecret,
    config.Workers,
    CancellationToken.None);

var resourceSnapshot = host.CaptureResourceSnapshot();
var topSql = host.QueryTopSqlStats(12);
var completedAt = DateTimeOffset.UtcNow;

var report = new PerfRunReport(
    label,
    startedAt,
    completedAt,
    $"Local Kestrel Release + SQL Server 2022 ({Environment.ProcessorCount} cores)",
    scenarioMetrics,
    workerMetrics,
    endurance,
    recovery,
    resourceSnapshot,
    topSql);

File.WriteAllText(reportFile, JsonSerializer.Serialize(report, jsonOptions));

Console.WriteLine();
Console.WriteLine($"=== Summary ({label}) ===");
foreach (var s in scenarioMetrics)
{
    Console.WriteLine(
        $"{s.Level,-22} | {s.ScenarioName,-26} | Req={s.TotalRequests,5} Ok={s.SuccessfulRequests,5} Fail={s.FailedRequests,3} | " +
        $"RPS={s.Rps,6:0.0} | Mean={s.MeanMs,6:0.0}ms P50={s.MedianMs,6:0.0}ms P90={s.P90Ms,6:0.0}ms P95={s.P95Ms,6:0.0}ms P99={s.P99Ms,6:0.0}ms Max={s.MaxMs,6:0.0}ms | " +
        $"2xx={s.Http2xx} 4xx={s.Http4xx} 5xx={s.Http5xx}");
}

Console.WriteLine();
Console.WriteLine("=== Background Worker Throughput ===");
foreach (var w in workerMetrics)
{
    Console.WriteLine(
        $"{w.WorkerName,-26} | Seeded={w.JobsSeeded,3} Processed={w.JobsProcessed,3} Retries={w.RetriesObserved,2} Dead={w.FailedOrDeadLetterCount,2} Backlog={w.BacklogRemaining,2} | " +
        $"Duration={w.TotalDurationMs,7:0.0}ms | Avg={w.AvgJobDurationMs,6:0.0}ms | Rate={w.JobsPerSecond,6:0.0} jobs/s | HeapDelta={w.ManagedMemoryDeltaMb,5:0.00}MB");
}

if (endurance is not null)
{
    Console.WriteLine();
    Console.WriteLine(
        $"Endurance Stability: VUs={endurance.VirtualUsers}, Dur={endurance.DurationSeconds}s, StartWS={endurance.StartWorkingSetMb}MB -> EndWS={endurance.EndWorkingSetMb}MB (Delta={endurance.MemoryDeltaMb}MB), " +
        $"H1Mean={endurance.FirstHalfMeanMs}ms -> H2Mean={endurance.SecondHalfMeanMs}ms (Drift={endurance.MeanLatencyDriftPct}%)");
}

if (recovery is not null)
{
    Console.WriteLine(
        $"Recovery Drill: Burst={recovery.BurstRequests} (429={recovery.BurstRateLimited429Count}, 5xx={recovery.Burst5xxCount}) -> Recovery={recovery.RecoveryTotalRequests} (2xx={recovery.Recovery2xxCount}, 5xx={recovery.Recovery5xxCount}, P95={recovery.RecoveryP95Ms}ms, Clean={recovery.RecoveredCleanly})");
}

Console.WriteLine($"Resources: AvgCPU={resourceSnapshot.AvgApiCpuPercent}%, PeakWS={resourceSnapshot.PeakApiWorkingSetMb}MB, FinalWS={resourceSnapshot.FinalApiWorkingSetMb}MB, PeakSqlConns={resourceSnapshot.PeakSqlConnections}");
Console.WriteLine($"Report written to: {reportFile}");

static string ResolveRepoRoot()
{
    var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (dir is not null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "PaymentGateway.sln")))
        {
            return dir.FullName;
        }
        dir = dir.Parent;
    }
    return Directory.GetCurrentDirectory();
}

static string? GetArgValue(string[] args, string flag)
{
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
        {
            return args[i + 1];
        }
    }
    return null;
}

static int? GetArgInt(string[] args, string flag)
{
    var val = GetArgValue(args, flag);
    return int.TryParse(val, out var parsed) && parsed > 0 ? parsed : null;
}
