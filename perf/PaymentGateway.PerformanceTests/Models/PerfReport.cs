namespace PaymentGateway.PerformanceTests.Models;

public sealed record PerfRunReport(
    string RunLabel,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    string EnvironmentDescription,
    IReadOnlyList<ScenarioMetricSummary> ScenarioMetrics,
    IReadOnlyList<WorkerBenchmarkMetric> WorkerMetrics,
    EnduranceStabilitySummary? EnduranceStability,
    RecoveryCheckSummary? RecoveryCheck,
    SystemResourceSnapshot Resources,
    IReadOnlyList<SqlQueryStatDto> TopSqlQueries);

public sealed record ScenarioMetricSummary(
    string Level,
    string ScenarioName,
    long TotalRequests,
    long SuccessfulRequests,
    long FailedRequests,
    double Rps,
    double MeanMs,
    double MedianMs,
    double P90Ms,
    double P95Ms,
    double P99Ms,
    double MaxMs,
    long Http2xx,
    long Http4xx,
    long Http5xx,
    long TimeoutCount,
    IReadOnlyDictionary<string, long> StatusBreakdown);

public sealed record WorkerBenchmarkMetric(
    string WorkerName,
    int JobsSeeded,
    int JobsProcessed,
    int RetriesObserved,
    int FailedOrDeadLetterCount,
    int BacklogRemaining,
    double TotalDurationMs,
    double AvgJobDurationMs,
    double JobsPerSecond,
    double ManagedMemoryDeltaMb);

public sealed record EnduranceStabilitySummary(
    int VirtualUsers,
    int DurationSeconds,
    double StartWorkingSetMb,
    double EndWorkingSetMb,
    double MemoryDeltaMb,
    double FirstHalfMeanMs,
    double SecondHalfMeanMs,
    double MeanLatencyDriftPct);

public sealed record RecoveryCheckSummary(
    int BurstRequests,
    int BurstRateLimited429Count,
    int Burst5xxCount,
    int RecoveryTotalRequests,
    int Recovery2xxCount,
    int Recovery5xxCount,
    double RecoveryP95Ms,
    bool RecoveredCleanly);

public sealed record SystemResourceSnapshot(
    double AvgApiCpuPercent,
    double PeakApiWorkingSetMb,
    double FinalApiWorkingSetMb,
    int PeakSqlConnections,
    int ActiveSqlSessionsForPerfDb,
    string MachineSummary);

public sealed record SqlQueryStatDto(
    long ExecutionCount,
    double TotalElapsedMs,
    double AvgElapsedMs,
    double MaxElapsedMs,
    double AvgWorkerCpuMs,
    long AvgLogicalReads,
    string QuerySnippet);
