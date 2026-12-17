using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using NBomber.Contracts;
using NBomber.CSharp;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Infrastructure.Webhooks;
using PaymentGateway.PerformanceTests.Harness;
using PaymentGateway.PerformanceTests.Models;

namespace PaymentGateway.PerformanceTests.Scenarios;

public static class ApiLoadScenarios
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public sealed class ScenarioMetricsCollector
    {
        private readonly ConcurrentQueue<double> _latenciesMs = new();
        private readonly ConcurrentDictionary<string, long> _statusCounts = new(StringComparer.Ordinal);
        private long _total;
        private long _success;
        private long _failed;
        private long _http2xx;
        private long _http4xx;
        private long _http5xx;
        private long _timeouts;

        public void Record(int? statusCode, double elapsedMs, bool isExpectedSuccess)
        {
            Interlocked.Increment(ref _total);
            _latenciesMs.Enqueue(elapsedMs);

            if (isExpectedSuccess)
                Interlocked.Increment(ref _success);
            else
                Interlocked.Increment(ref _failed);

            if (!statusCode.HasValue)
            {
                Interlocked.Increment(ref _timeouts);
                _statusCounts.AddOrUpdate("timeout_or_net_err", 1, (_, v) => v + 1);
                return;
            }

            var code = statusCode.Value;
            var key = code.ToString();
            _statusCounts.AddOrUpdate(key, 1, (_, v) => v + 1);

            if (code is >= 200 and < 300) Interlocked.Increment(ref _http2xx);
            else if (code is >= 400 and < 500) Interlocked.Increment(ref _http4xx);
            else if (code >= 500) Interlocked.Increment(ref _http5xx);
        }

        public ScenarioMetricSummary Summarize(string level, string scenarioName, double durationSeconds)
        {
            var sorted = _latenciesMs.ToArray();
            Array.Sort(sorted);

            var total = Interlocked.Read(ref _total);
            var safeDuration = Math.Max(0.1d, durationSeconds);

            return new ScenarioMetricSummary(
                level,
                scenarioName,
                total,
                Interlocked.Read(ref _success),
                Interlocked.Read(ref _failed),
                Math.Round(total / safeDuration, 2),
                sorted.Length > 0 ? Math.Round(sorted.Average(), 2) : 0d,
                Percentile(sorted, 0.50),
                Percentile(sorted, 0.90),
                Percentile(sorted, 0.95),
                Percentile(sorted, 0.99),
                sorted.Length > 0 ? Math.Round(sorted[^1], 2) : 0d,
                Interlocked.Read(ref _http2xx),
                Interlocked.Read(ref _http4xx),
                Interlocked.Read(ref _http5xx),
                Interlocked.Read(ref _timeouts),
                _statusCounts.ToDictionary(k => k.Key, v => v.Value));
        }

        private static double Percentile(double[] sorted, double pct)
        {
            if (sorted.Length == 0) return 0d;
            var idx = (int)Math.Ceiling(pct * sorted.Length) - 1;
            idx = Math.Clamp(idx, 0, sorted.Length - 1);
            return Math.Round(sorted[idx], 2);
        }
    }

    public static async Task<(
        IReadOnlyList<ScenarioMetricSummary> Summaries,
        EnduranceStabilitySummary? EnduranceStability,
        RecoveryCheckSummary? RecoveryCheck)> RunSuiteAsync(
        PerfEnvironmentHost host,
        PerfConfig config,
        string profile,
        string reportFolder,
        CancellationToken cancellationToken)
    {
        var state = host.State;
        var (superToken, superCookies, superCsrf) = await host.LoginAdminAsync(state.AdminEmail, state.AdminPassword, cancellationToken);
        var (readOnlyToken, _, _) = await host.LoginAdminAsync(state.ReadOnlyEmail, state.ReadOnlyPassword, cancellationToken);

        using var httpClient = new HttpClient(new SocketsHttpHandler
        {
            MaxConnectionsPerServer = 200,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            BaseAddress = new Uri(state.BaseUrl),
            Timeout = TimeSpan.FromSeconds(15)
        };

        var results = new List<ScenarioMetricSummary>();
        EnduranceStabilitySummary? enduranceSummary = null;
        RecoveryCheckSummary? recoverySummary = null;

        bool RunLevel(string name) =>
            string.Equals(profile, "all", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(profile, name, StringComparison.OrdinalIgnoreCase);

        if (RunLevel("baseline"))
        {
            results.AddRange(await RunIndividualScenariosAsync(
                "Level1_Baseline",
                config.Levels.BaselineVirtualUsers,
                config.Levels.BaselineDurationSeconds,
                httpClient,
                state,
                superToken,
                superCookies,
                superCsrf,
                readOnlyToken,
                reportFolder));
        }

        if (RunLevel("load"))
        {
            results.AddRange(await RunMixedWorkloadAsync(
                "Level2_Load",
                Simulation.KeepConstant(config.Levels.LoadVirtualUsers, TimeSpan.FromSeconds(config.Levels.LoadDurationSeconds)),
                config.Levels.LoadDurationSeconds,
                httpClient,
                state,
                superToken,
                readOnlyToken,
                reportFolder));
        }

        if (RunLevel("stress"))
        {
            var stages = config.Levels.StressStagesVirtualUsers;
            var stageDur = TimeSpan.FromSeconds(config.Levels.StressStageDurationSeconds);
            var simulations = stages
                .Select(vu => Simulation.KeepConstant(vu, stageDur))
                .ToArray();
            var totalSec = stages.Length * config.Levels.StressStageDurationSeconds;

            results.AddRange(await RunStressMixAsync(
                "Level3_Stress",
                simulations,
                totalSec,
                httpClient,
                state,
                superToken,
                reportFolder));
        }

        if (RunLevel("spike"))
        {
            var d = TimeSpan.FromSeconds(config.Levels.SpikeStageDurationSeconds);
            var simulations = new[]
            {
                Simulation.KeepConstant(config.Levels.SpikeWarmupVirtualUsers, d),
                Simulation.KeepConstant(config.Levels.SpikePeakVirtualUsers, d),
                Simulation.KeepConstant(config.Levels.SpikeWarmupVirtualUsers, d)
            };
            var totalSec = config.Levels.SpikeStageDurationSeconds * 3;

            results.AddRange(await RunStressMixAsync(
                "Level4_Spike",
                simulations,
                totalSec,
                httpClient,
                state,
                superToken,
                reportFolder));
        }

        if (RunLevel("endurance"))
        {
            var halfSec = Math.Max(3, config.Levels.EnduranceDurationSeconds / 2);
            var startMem = host.GetCurrentApiWorkingSetMb();

            var firstHalf = await RunStressMixAsync(
                "Level5_Endurance_Half1",
                [Simulation.KeepConstant(config.Levels.EnduranceVirtualUsers, TimeSpan.FromSeconds(halfSec))],
                halfSec,
                httpClient,
                state,
                superToken,
                reportFolder);

            var secondHalf = await RunStressMixAsync(
                "Level5_Endurance_Half2",
                [Simulation.KeepConstant(config.Levels.EnduranceVirtualUsers, TimeSpan.FromSeconds(halfSec))],
                halfSec,
                httpClient,
                state,
                superToken,
                reportFolder);

            var endMem = host.GetCurrentApiWorkingSetMb();
            results.AddRange(firstHalf);
            results.AddRange(secondHalf);

            var h1Mean = firstHalf.First().MeanMs;
            var h2Mean = secondHalf.First().MeanMs;
            var driftPct = h1Mean > 0 ? Math.Round(((h2Mean - h1Mean) / h1Mean) * 100d, 2) : 0d;

            enduranceSummary = new EnduranceStabilitySummary(
                config.Levels.EnduranceVirtualUsers,
                halfSec * 2,
                startMem,
                endMem,
                Math.Round(endMem - startMem, 2),
                h1Mean,
                h2Mean,
                driftPct);
        }

        if (RunLevel("recovery"))
        {
            recoverySummary = await RunRecoveryDrillAsync(
                host,
                config,
                httpClient,
                state,
                superToken,
                reportFolder,
                cancellationToken);
        }

        return (results, enduranceSummary, recoverySummary);
    }

    private static async Task<IReadOnlyList<ScenarioMetricSummary>> RunIndividualScenariosAsync(
        string levelName,
        int virtualUsers,
        int durationSeconds,
        HttpClient httpClient,
        SeededPerfState state,
        string superToken,
        string superCookies,
        string superCsrf,
        string readOnlyToken,
        string reportFolder)
    {
        var dur = TimeSpan.FromSeconds(durationSeconds);
        var sim = Simulation.KeepConstant(virtualUsers, dur);

        var authCollector = new ScenarioMetricsCollector();
        var merchantsCollector = new ScenarioMetricsCollector();
        var paymentsCollector = new ScenarioMetricsCollector();
        var refundsCollector = new ScenarioMetricsCollector();
        var webhooksCollector = new ScenarioMetricsCollector();
        var dashboardCollector = new ScenarioMetricsCollector();

        var authScenario = BuildAuthScenario("A_Authentication", sim, authCollector, httpClient, state, superToken, superCookies, superCsrf, readOnlyToken);
        var merchantScenario = BuildMerchantScenario("B_MerchantManagement", sim, merchantsCollector, httpClient, state, superToken);
        var paymentScenario = BuildPaymentScenario("C_PaymentManagement", sim, paymentsCollector, httpClient, state);
        var refundScenario = BuildRefundScenario("D_RefundManagement", sim, refundsCollector, httpClient, state, superToken);
        var webhookScenario = BuildWebhookScenario("E_WebhookProcessing", sim, webhooksCollector, httpClient, state);
        var dashboardScenario = BuildDashboardScenario("F_DashboardAnalytics", sim, dashboardCollector, httpClient, state, superToken);

        NBomberRunner
            .RegisterScenarios(authScenario, merchantScenario, paymentScenario, refundScenario, webhookScenario, dashboardScenario)
            .WithReportFolder(Path.Combine(reportFolder, levelName))
            .WithReportFormats(NBomber.Contracts.Stats.ReportFormat.Md, NBomber.Contracts.Stats.ReportFormat.Csv)
            .Run();

        await Task.CompletedTask;
        return
        [
            authCollector.Summarize(levelName, "A_Authentication", durationSeconds),
            merchantsCollector.Summarize(levelName, "B_MerchantManagement", durationSeconds),
            paymentsCollector.Summarize(levelName, "C_PaymentManagement", durationSeconds),
            refundsCollector.Summarize(levelName, "D_RefundManagement", durationSeconds),
            webhooksCollector.Summarize(levelName, "E_WebhookProcessing", durationSeconds),
            dashboardCollector.Summarize(levelName, "F_DashboardAnalytics", durationSeconds)
        ];
    }

    private static async Task<IReadOnlyList<ScenarioMetricSummary>> RunMixedWorkloadAsync(
        string levelName,
        LoadSimulation simulation,
        int durationSeconds,
        HttpClient httpClient,
        SeededPerfState state,
        string superToken,
        string readOnlyToken,
        string reportFolder)
    {
        var authVu = Math.Max(1, durationSeconds > 0 ? 2 : 1);
        var authCollector = new ScenarioMetricsCollector();
        var merchantCollector = new ScenarioMetricsCollector();
        var paymentCollector = new ScenarioMetricsCollector();
        var refundCollector = new ScenarioMetricsCollector();
        var webhookCollector = new ScenarioMetricsCollector();
        var dashboardCollector = new ScenarioMetricsCollector();

        var dur = TimeSpan.FromSeconds(durationSeconds);
        var paymentSim = simulation;
        var smallSim = Simulation.KeepConstant(Math.Max(2, authVu), dur);

        NBomberRunner
            .RegisterScenarios(
                BuildPaymentScenario("C_PaymentManagement", paymentSim, paymentCollector, httpClient, state),
                BuildMerchantScenario("B_MerchantManagement", smallSim, merchantCollector, httpClient, state, superToken),
                BuildRefundScenario("D_RefundManagement", smallSim, refundCollector, httpClient, state, superToken),
                BuildWebhookScenario("E_WebhookProcessing", smallSim, webhookCollector, httpClient, state),
                BuildDashboardScenario("F_DashboardAnalytics", smallSim, dashboardCollector, httpClient, state, superToken),
                BuildJwtRbacScenario("A_AuthJwtAndRbac", smallSim, authCollector, httpClient, superToken, readOnlyToken))
            .WithReportFolder(Path.Combine(reportFolder, levelName))
            .WithReportFormats(NBomber.Contracts.Stats.ReportFormat.Md, NBomber.Contracts.Stats.ReportFormat.Csv)
            .Run();

        await Task.CompletedTask;
        return
        [
            authCollector.Summarize(levelName, "A_AuthJwtAndRbac", durationSeconds),
            merchantCollector.Summarize(levelName, "B_MerchantManagement", durationSeconds),
            paymentCollector.Summarize(levelName, "C_PaymentManagement", durationSeconds),
            refundCollector.Summarize(levelName, "D_RefundManagement", durationSeconds),
            webhookCollector.Summarize(levelName, "E_WebhookProcessing", durationSeconds),
            dashboardCollector.Summarize(levelName, "F_DashboardAnalytics", durationSeconds)
        ];
    }

    private static async Task<IReadOnlyList<ScenarioMetricSummary>> RunStressMixAsync(
        string levelName,
        LoadSimulation[] simulations,
        int totalDurationSeconds,
        HttpClient httpClient,
        SeededPerfState state,
        string superToken,
        string reportFolder)
    {
        var mixCollector = new ScenarioMetricsCollector();
        var seq = 0L;

        var scenario = Scenario.Create("Mixed_Core_Payment_And_Read_Stress", async context =>
        {
            var step = Interlocked.Increment(ref seq);
            var mod = step % 5;

            if (mod == 0 || mod == 1)
            {
                // 40% Payment Create (Mock provider)
                return await ExecuteJsonRequestAsync(
                    httpClient,
                    HttpMethod.Post,
                    "/api/v1/payments",
                    new
                    {
                        amount = 1500,
                        currency = "USD",
                        merchantReference = $"STRESS-{Guid.NewGuid():N}",
                        description = "Stress create payment",
                        captureImmediately = true
                    },
                    authBearer: state.MerchantApiKey,
                    idempotencyKey: $"stress-pay-{Guid.NewGuid():N}",
                    collector: mixCollector,
                    expectedCodes: [200, 201, 202]);
            }

            if (mod == 2)
            {
                // 20% Payment Get by ID
                var payId = state.SeededPaymentIds[(int)(step % state.SeededPaymentIds.Count)];
                return await ExecuteGetAsync(
                    httpClient,
                    $"/api/v1/payments/{payId}",
                    authBearer: state.MerchantApiKey,
                    collector: mixCollector,
                    expectedCodes: [200]);
            }

            if (mod == 3)
            {
                // 20% Admin Merchants search/filter
                return await ExecuteGetAsync(
                    httpClient,
                    "/api/v1/admin/merchants?status=Active&pageSize=20",
                    authBearer: superToken,
                    collector: mixCollector,
                    expectedCodes: [200]);
            }

            // 20% Dashboard summary
            return await ExecuteGetAsync(
                httpClient,
                "/api/v1/admin/dashboard/summary",
                authBearer: superToken,
                collector: mixCollector,
                expectedCodes: [200]);
        })
        .WithoutWarmUp()
        .WithLoadSimulations(simulations);

        NBomberRunner
            .RegisterScenarios(scenario)
            .WithReportFolder(Path.Combine(reportFolder, levelName))
            .WithReportFormats(NBomber.Contracts.Stats.ReportFormat.Md, NBomber.Contracts.Stats.ReportFormat.Csv)
            .Run();

        await Task.CompletedTask;
        return [mixCollector.Summarize(levelName, "Mixed_Core_Stress", totalDurationSeconds)];
    }

    private static async Task<RecoveryCheckSummary> RunRecoveryDrillAsync(
        PerfEnvironmentHost host,
        PerfConfig config,
        HttpClient httpClient,
        SeededPerfState state,
        string superToken,
        string reportFolder,
        CancellationToken cancellationToken)
    {
        // Trigger rate-limiter saturation burst on CredentialManage endpoint (configured PermitLimit=25 / 5s)
        var burstTasks = Enumerable.Range(0, config.Levels.RecoveryBurstRequests)
            .Select(async i =>
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/admin/merchants/{state.MerchantPublicId}/credentials")
                {
                    Content = JsonContent.Create(new
                    {
                        name = $"recovery-burst-key-{i}",
                        scopes = new[] { "payments:read" },
                        environment = "test"
                    })
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", superToken);
                using var resp = await httpClient.SendAsync(req, cancellationToken);
                return (int)resp.StatusCode;
            })
            .ToArray();

        var burstStatuses = await Task.WhenAll(burstTasks);
        var burst429 = burstStatuses.Count(c => c == 429);
        var burst5xx = burstStatuses.Count(c => c >= 500);

        // Wait for rate-limit window + system settle
        await Task.Delay(TimeSpan.FromSeconds(config.Levels.RecoverySettleSeconds + 1), cancellationToken);

        // Verify steady post-overload traffic recovers with zero 5xx and healthy latency
        var recoveryCollector = new ScenarioMetricsCollector();
        var sim = Simulation.KeepConstant(
            config.Levels.RecoveryLowVirtualUsers,
            TimeSpan.FromSeconds(config.Levels.RecoverySettleSeconds));

        var recScenario = BuildJwtRbacScenario(
            "Recovery_SteadyCheck",
            sim,
            recoveryCollector,
            httpClient,
            superToken,
            superToken);

        NBomberRunner
            .RegisterScenarios(recScenario)
            .WithReportFolder(Path.Combine(reportFolder, "Level6_Recovery"))
            .WithReportFormats(NBomber.Contracts.Stats.ReportFormat.Md)
            .Run();

        var summary = recoveryCollector.Summarize("Level6_Recovery", "Recovery_SteadyCheck", config.Levels.RecoverySettleSeconds);
        return new RecoveryCheckSummary(
            burstStatuses.Length,
            burst429,
            burst5xx,
            (int)summary.TotalRequests,
            (int)summary.Http2xx,
            (int)summary.Http5xx,
            summary.P95Ms,
            burst5xx == 0 && summary.Http5xx == 0 && summary.Http2xx > 0);
    }

    private static ScenarioProps BuildAuthScenario(
        string name,
        LoadSimulation simulation,
        ScenarioMetricsCollector collector,
        HttpClient httpClient,
        SeededPerfState state,
        string superToken,
        string superCookies,
        string superCsrf,
        string readOnlyToken)
    {
        var seq = 0L;
        return Scenario.Create(name, async _ =>
        {
            var i = Interlocked.Increment(ref seq);
            var op = i % 10;

            if (op == 0)
            {
                // Real PBKDF2 Admin Login
                return await ExecuteJsonRequestAsync(
                    httpClient,
                    HttpMethod.Post,
                    "/api/v1/auth/login",
                    new { email = state.AdminEmail, password = state.AdminPassword },
                    authBearer: null,
                    idempotencyKey: null,
                    collector: collector,
                    expectedCodes: [200]);
            }

            if (op == 1)
            {
                // Unauthorized check (expected 401)
                return await ExecuteGetAsync(
                    httpClient,
                    "/api/v1/admin/merchants",
                    authBearer: "invalid.jwt.token",
                    collector: collector,
                    expectedCodes: [401]);
            }

            if (op == 2)
            {
                // RBAC check (ReadOnly user hitting SuperAdmin backup trigger -> expected 403)
                return await ExecuteJsonRequestAsync(
                    httpClient,
                    HttpMethod.Post,
                    "/api/v1/admin/backups",
                    new { backupType = "Full" },
                    authBearer: readOnlyToken,
                    idempotencyKey: null,
                    collector: collector,
                    expectedCodes: [403]);
            }

            // 70% JWT GET /api/v1/auth/me
            return await ExecuteGetAsync(
                httpClient,
                "/api/v1/auth/me",
                authBearer: superToken,
                collector: collector,
                expectedCodes: [200]);
        })
        .WithoutWarmUp()
        .WithLoadSimulations(simulation);
    }

    private static ScenarioProps BuildJwtRbacScenario(
        string name,
        LoadSimulation simulation,
        ScenarioMetricsCollector collector,
        HttpClient httpClient,
        string superToken,
        string readOnlyToken)
    {
        var seq = 0L;
        return Scenario.Create(name, async _ =>
        {
            var i = Interlocked.Increment(ref seq);
            if (i % 5 == 0)
            {
                return await ExecuteGetAsync(
                    httpClient,
                    "/api/v1/admin/merchants",
                    authBearer: "bad_token",
                    collector: collector,
                    expectedCodes: [401]);
            }

            return await ExecuteGetAsync(
                httpClient,
                "/api/v1/auth/me",
                authBearer: i % 2 == 0 ? superToken : readOnlyToken,
                collector: collector,
                expectedCodes: [200]);
        })
        .WithoutWarmUp()
        .WithLoadSimulations(simulation);
    }

    private static ScenarioProps BuildMerchantScenario(
        string name,
        LoadSimulation simulation,
        ScenarioMetricsCollector collector,
        HttpClient httpClient,
        SeededPerfState state,
        string superToken)
    {
        var seq = 0L;
        return Scenario.Create(name, async _ =>
        {
            var i = Interlocked.Increment(ref seq);
            var url = (i % 4) switch
            {
                0 => "/api/v1/admin/merchants?pageSize=20&sortBy=createdAtUtc&sortDirection=desc",
                1 => "/api/v1/admin/merchants?search=Synthetic&status=Active&pageSize=10",
                2 => $"/api/v1/admin/merchants/{state.MerchantPublicId}",
                _ => $"/api/v1/admin/merchants?status=Active&fromUtc={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-30).ToString("O"))}&pageSize=10"
            };

            return await ExecuteGetAsync(httpClient, url, superToken, collector, [200]);
        })
        .WithoutWarmUp()
        .WithLoadSimulations(simulation);
    }

    private static ScenarioProps BuildPaymentScenario(
        string name,
        LoadSimulation simulation,
        ScenarioMetricsCollector collector,
        HttpClient httpClient,
        SeededPerfState state)
    {
        var seq = 0L;
        const string sharedReplayKey = "perf-idempotent-replay-payment-v1";
        var sharedReplayPayload = new
        {
            amount = 2500,
            currency = "USD",
            merchantReference = "PERF-IDEMPOTENT-FIXED-REF-1",
            description = "Idempotent replay check",
            captureImmediately = true
        };

        return Scenario.Create(name, async _ =>
        {
            var i = Interlocked.Increment(ref seq);
            var op = i % 5;

            if (op == 0 || op == 1)
            {
                return await ExecuteJsonRequestAsync(
                    httpClient,
                    HttpMethod.Post,
                    "/api/v1/payments",
                    new
                    {
                        amount = 1500 + (i % 500),
                        currency = "USD",
                        merchantReference = $"PERF-PAY-{Guid.NewGuid():N}",
                        description = "Load test payment",
                        captureImmediately = true
                    },
                    authBearer: state.MerchantApiKey,
                    idempotencyKey: $"perf-pay-{Guid.NewGuid():N}",
                    collector: collector,
                    expectedCodes: [200, 201, 202]);
            }

            if (op == 2)
            {
                // Idempotent replay verification under concurrent load
                return await ExecuteJsonRequestAsync(
                    httpClient,
                    HttpMethod.Post,
                    "/api/v1/payments",
                    sharedReplayPayload,
                    authBearer: state.MerchantApiKey,
                    idempotencyKey: sharedReplayKey,
                    collector: collector,
                    expectedCodes: [200, 201, 202, 409]);
            }

            if (op == 3)
            {
                var payId = state.SeededPaymentIds[(int)(i % state.SeededPaymentIds.Count)];
                return await ExecuteGetAsync(
                    httpClient,
                    $"/api/v1/payments/{payId}",
                    state.MerchantApiKey,
                    collector,
                    [200]);
            }

            return await ExecuteGetAsync(
                httpClient,
                "/api/v1/payments?pageSize=20",
                state.MerchantApiKey,
                collector,
                [200]);
        })
        .WithoutWarmUp()
        .WithLoadSimulations(simulation);
    }

    private static ScenarioProps BuildRefundScenario(
        string name,
        LoadSimulation simulation,
        ScenarioMetricsCollector collector,
        HttpClient httpClient,
        SeededPerfState state,
        string superToken)
    {
        var seq = 0L;
        return Scenario.Create(name, async _ =>
        {
            var i = Interlocked.Increment(ref seq);
            var op = i % 3;

            if (op == 0 && state.SeededRefundablePaymentIds.Count > 0)
            {
                // Partial refund against pre-seeded large captured payments
                var payId = state.SeededRefundablePaymentIds[(int)(i % state.SeededRefundablePaymentIds.Count)];
                return await ExecuteJsonRequestAsync(
                    httpClient,
                    HttpMethod.Post,
                    $"/api/v1/payments/{payId}/refunds",
                    new
                    {
                        amount = 100,
                        reason = "Perf partial refund",
                        merchantReference = $"PERF-REF-{Guid.NewGuid():N}"
                    },
                    authBearer: state.MerchantApiKey,
                    idempotencyKey: $"perf-ref-{Guid.NewGuid():N}",
                    collector: collector,
                    expectedCodes: [200, 201, 202, 409]);
            }

            if (op == 1 && state.SeededRefundIds.Count > 0)
            {
                var refId = state.SeededRefundIds[(int)(i % state.SeededRefundIds.Count)];
                return await ExecuteGetAsync(
                    httpClient,
                    $"/api/v1/refunds/{refId}",
                    state.MerchantApiKey,
                    collector,
                    [200]);
            }

            return await ExecuteGetAsync(
                httpClient,
                "/api/v1/admin/refunds?pageSize=20",
                superToken,
                collector,
                [200]);
        })
        .WithoutWarmUp()
        .WithLoadSimulations(simulation);
    }

    private static ScenarioProps BuildWebhookScenario(
        string name,
        LoadSimulation simulation,
        ScenarioMetricsCollector collector,
        HttpClient httpClient,
        SeededPerfState state)
    {
        var seq = 0L;
        const string duplicateEventId = "evt_perf_duplicate_replay_fixed";

        return Scenario.Create(name, async _ =>
        {
            var i = Interlocked.Increment(ref seq);
            var op = i % 5;

            var eventId = op == 4 ? duplicateEventId : $"evt_perf_{Guid.NewGuid():N}";
            var json = JsonSerializer.Serialize(new
            {
                eventId,
                eventType = "payment.captured",
                providerReference = $"mock_wh_{i}",
                capturedMinorUnits = 2500L,
                occurredAtUtc = DateTimeOffset.UtcNow
            }, JsonOptions);

            var rawBytes = Encoding.UTF8.GetBytes(json);
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var sigHex = MockProviderWebhookHandler.ComputeSignatureHex(
                op == 3 ? "wrong_secret_for_auth_check" : state.MockWebhookSecret,
                ts,
                rawBytes);

            var expected = op == 3 ? new[] { 401 } : new[] { 200 };
            var start = Stopwatch.GetTimestamp();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/mock")
                {
                    Content = new ByteArrayContent(rawBytes)
                };
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                req.Headers.TryAddWithoutValidation(MockProviderWebhookHandler.SignatureHeaderName, $"t={ts},v1={sigHex}");

                using var resp = await httpClient.SendAsync(req);
                var code = (int)resp.StatusCode;
                var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var ok = expected.Contains(code);
                collector.Record(code, ms, ok);
                return ok ? Response.Ok(statusCode: code.ToString(), sizeBytes: rawBytes.Length) : Response.Fail(statusCode: code.ToString());
            }
            catch
            {
                var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                collector.Record(null, ms, false);
                return Response.Fail(statusCode: "timeout");
            }
        })
        .WithoutWarmUp()
        .WithLoadSimulations(simulation);
    }

    private static ScenarioProps BuildDashboardScenario(
        string name,
        LoadSimulation simulation,
        ScenarioMetricsCollector collector,
        HttpClient httpClient,
        SeededPerfState state,
        string superToken)
    {
        var seq = 0L;
        return Scenario.Create(name, async _ =>
        {
            var i = Interlocked.Increment(ref seq);
            var from = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-30).ToString("O"));
            var to = Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"));

            var url = (i % 3) switch
            {
                0 => $"/api/v1/admin/dashboard/summary?fromUtc={from}&toUtc={to}",
                1 => $"/api/v1/admin/dashboard/analytics?fromUtc={from}&toUtc={to}&currency=USD",
                _ => $"/api/v1/admin/merchants/{state.MerchantPublicId}/payments/summary?fromUtc={from}&toUtc={to}"
            };

            return await ExecuteGetAsync(httpClient, url, superToken, collector, [200]);
        })
        .WithoutWarmUp()
        .WithLoadSimulations(simulation);
    }

    private static async Task<IResponse> ExecuteGetAsync(
        HttpClient httpClient,
        string url,
        string? authBearer,
        ScenarioMetricsCollector collector,
        int[] expectedCodes)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(authBearer))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authBearer);
            }

            using var resp = await httpClient.SendAsync(req);
            var code = (int)resp.StatusCode;
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var ok = expectedCodes.Contains(code);
            collector.Record(code, ms, ok);
            return ok ? Response.Ok(statusCode: code.ToString()) : Response.Fail(statusCode: code.ToString());
        }
        catch
        {
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            collector.Record(null, ms, false);
            return Response.Fail(statusCode: "timeout");
        }
    }

    private static async Task<IResponse> ExecuteJsonRequestAsync(
        HttpClient httpClient,
        HttpMethod method,
        string url,
        object body,
        string? authBearer,
        string? idempotencyKey,
        ScenarioMetricsCollector collector,
        int[] expectedCodes)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            using var req = new HttpRequestMessage(method, url)
            {
                Content = JsonContent.Create(body, options: JsonOptions)
            };
            if (!string.IsNullOrWhiteSpace(authBearer))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authBearer);
            }
            if (!string.IsNullOrWhiteSpace(idempotencyKey))
            {
                req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
            }

            using var resp = await httpClient.SendAsync(req);
            var code = (int)resp.StatusCode;
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var ok = expectedCodes.Contains(code);
            collector.Record(code, ms, ok);
            return ok ? Response.Ok(statusCode: code.ToString()) : Response.Fail(statusCode: code.ToString());
        }
        catch
        {
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            collector.Record(null, ms, false);
            return Response.Fail(statusCode: "timeout");
        }
    }
}
