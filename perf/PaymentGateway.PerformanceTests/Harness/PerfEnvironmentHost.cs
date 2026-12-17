using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PaymentGateway.Application;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.ValueObjects;
using PaymentGateway.Infrastructure;
using PaymentGateway.Infrastructure.Persistence.Context;
using PaymentGateway.PerformanceTests.Models;

namespace PaymentGateway.PerformanceTests.Harness;

public sealed record SeededPerfState(
    string BaseUrl,
    string DatabaseName,
    string ConnectionString,
    string AdminEmail,
    string AdminPassword,
    string ReadOnlyEmail,
    string ReadOnlyPassword,
    string ProvisioningAdminKey,
    string MockWebhookSecret,
    string MerchantPublicId,
    string MerchantApiKey,
    IReadOnlyList<string> SeededMerchantIds,
    IReadOnlyList<string> SeededPaymentIds,
    IReadOnlyList<string> SeededRefundablePaymentIds,
    IReadOnlyList<string> SeededRefundIds);

public sealed class PerfEnvironmentHost : IAsyncDisposable
{
    private readonly PerfConfig _config;
    private readonly string _repoRoot;
    private readonly string _databaseName;
    private readonly string _connectionString;
    private Process? _apiProcess;
    private HttpClient? _adminSetupHttpClient;
    private readonly List<ProcessMetricSample> _cpuSamples = [];
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;

    public SeededPerfState State { get; private set; } = null!;

    public PerfEnvironmentHost(PerfConfig config, string repoRoot)
    {
        _config = config;
        _repoRoot = repoRoot;
        _databaseName = $"PaymentGatewayDb_Perf_{Guid.NewGuid():N}"[..36];
        _connectionString = string.Format(
            CultureInfo.InvariantCulture,
            config.SqlServerConnectionTemplate,
            _databaseName);
    }

    public async Task InitializeAsync(bool relaxRateLimitsForThroughputTests = true, CancellationToken cancellationToken = default)
    {
        var port = FindFreeTcpPort();
        var baseUrl = $"http://127.0.0.1:{port}";

        var jwtSigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        var mfaEncKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var webhookEncKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var mockWebhookSecret = $"whsec_perf_{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}";
        var provisioningKey = $"adm_perf_{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}";
        var adminEmail = "perf-superadmin@paymentgateway.local";
        var adminPassword = $"PerfAdmin#{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))}!";
        var readOnlyEmail = "perf-readonly@paymentgateway.local";
        var readOnlyPassword = $"PerfReadOnly#{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))}!";

        // Ensure database exists & run EF Core migrations + synthetic seed via Infrastructure DI
        var hostServices = BuildInfrastructureProvider(
            jwtSigningKey,
            mfaEncKey,
            webhookEncKey,
            mockWebhookSecret);

        await using var serviceProvider = hostServices;
        await using (var scope = serviceProvider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
            await db.Database.MigrateAsync(cancellationToken);

            State = await SeedSyntheticDataAsync(
                scope.ServiceProvider,
                db,
                baseUrl,
                adminEmail,
                adminPassword,
                readOnlyEmail,
                readOnlyPassword,
                provisioningKey,
                mockWebhookSecret,
                cancellationToken);
        }

        // Start real PaymentGateway.API Release process against isolated perf database
        var apiDll = Path.Combine(_repoRoot, "src", "PaymentGateway.API", "bin", "Release", "net10.0", "PaymentGateway.API.dll");
        if (!File.Exists(apiDll))
        {
            throw new FileNotFoundException(
                $"Release build of PaymentGateway.API was not found at '{apiDll}'. Run 'dotnet build PaymentGateway.sln -c Release' first.",
                apiDll);
        }

        var apiContentRoot = Path.Combine(_repoRoot, "src", "PaymentGateway.API");
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"exec \"{apiDll}\" --contentRoot \"{apiContentRoot}\"",
            WorkingDirectory = apiContentRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        psi.Environment["ASPNETCORE_URLS"] = baseUrl;
        psi.Environment["ConnectionStrings__Payments"] = _connectionString;
        psi.Environment["Jwt__SigningKey"] = jwtSigningKey;
        psi.Environment["Security__MfaEncryptionKey"] = mfaEncKey;
        psi.Environment["Security__WebhookSecretEncryptionKey"] = webhookEncKey;
        psi.Environment["Providers__Mock__WebhookSecret"] = mockWebhookSecret;
        psi.Environment["Providers__Mock__SimulatedLatencyMs"] = "0";
        psi.Environment["AdminAuth__ProvisioningKey"] = provisioningKey;
        psi.Environment["AdminAuth__AllowStaticProvisioningKey"] = "true";
        psi.Environment["Mfa__EnforceStrictAccess"] = "false";
        psi.Environment["Mfa__RequiredRoles__0"] = "None";
        psi.Environment["DevSeedAdmin__Enabled"] = "false";
        psi.Environment["Observability__EnableFileLogging"] = "false";
        psi.Environment["Serilog__MinimumLevel__Default"] = "Warning";
        psi.Environment["Serilog__MinimumLevel__Override__Microsoft"] = "Warning";
        psi.Environment["Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore.Database.Command"] = "Warning";

        if (relaxRateLimitsForThroughputTests)
        {
            psi.Environment["RateLimiting__PaymentCreate__PermitLimit"] = "100000";
            psi.Environment["RateLimiting__RefundCreate__PermitLimit"] = "100000";
            psi.Environment["RateLimiting__AuthLogin__PermitLimit"] = "100000";
            psi.Environment["RateLimiting__WebhookInbound__PermitLimit"] = "100000";
            // Keep CredentialManage tighter (25/60s) so Level 6 Recovery tests real 429 burst + clean recovery
            psi.Environment["RateLimiting__CredentialManage__PermitLimit"] = "25";
            psi.Environment["RateLimiting__CredentialManage__WindowSeconds"] = "5";
        }

        _apiProcess = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to launch PaymentGateway.API process.");

        // Drain stdout/stderr asynchronously so buffers never block the server
        _apiProcess.OutputDataReceived += (_, _) => { };
        _apiProcess.ErrorDataReceived += (_, _) => { };
        _apiProcess.BeginOutputReadLine();
        _apiProcess.BeginErrorReadLine();

        _adminSetupHttpClient = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(10) };

        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (_apiProcess.HasExited)
            {
                throw new InvalidOperationException($"PaymentGateway.API exited prematurely with code {_apiProcess.ExitCode}.");
            }

            try
            {
                using var resp = await _adminSetupHttpClient.GetAsync("/health/ready", cancellationToken);
                if (resp.StatusCode == HttpStatusCode.OK)
                {
                    StartResourceSampler();
                    return;
                }
            }
            catch
            {
                // Waiting for Kestrel startup
            }

            await Task.Delay(250, cancellationToken);
        }

        throw new TimeoutException($"PaymentGateway.API did not become ready at {baseUrl}/health/ready within 30s.");
    }

    public ServiceProvider BuildInfrastructureProvider(
        string jwtSigningKey,
        string mfaEncKey,
        string webhookEncKey,
        string mockWebhookSecret)
    {
        var configDict = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Payments"] = _connectionString,
            ["Jwt:SigningKey"] = jwtSigningKey,
            ["Security:MfaEncryptionKey"] = mfaEncKey,
            ["Security:WebhookSecretEncryptionKey"] = webhookEncKey,
            ["Providers:Mock:WebhookSecret"] = mockWebhookSecret,
            ["Providers:Mock:SimulatedLatencyMs"] = "0",
            ["PasswordHashing:Iterations"] = "100000",
            ["Observability:EnableFileLogging"] = "false"
        };

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configDict)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new PerfHostEnvironment(_repoRoot));
        services.AddApplication();
        services.AddInfrastructure(configuration);
        return services.BuildServiceProvider();
    }

    public async Task<(string AccessToken, string CookieHeader, string CsrfToken)> LoginAdminAsync(
        string email,
        string password,
        CancellationToken cancellationToken = default)
    {
        using var resp = await _adminSetupHttpClient!.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(email, password),
            cancellationToken);

        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadFromJsonAsync<AuthLoginResponseDto>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("Failed to deserialize login response.");

        var cookies = resp.Headers.TryGetValues("Set-Cookie", out var setCookies)
            ? string.Join("; ", setCookies.Select(c => c.Split(';')[0]))
            : string.Empty;

        return (body.AccessToken ?? string.Empty, cookies, body.CsrfToken ?? string.Empty);
    }

    public SystemResourceSnapshot CaptureResourceSnapshot()
    {
        var avgCpu = _cpuSamples.Count > 0 ? Math.Round(_cpuSamples.Average(s => s.CpuPercent), 2) : 0d;
        var peakMem = _cpuSamples.Count > 0 ? Math.Round(_cpuSamples.Max(s => s.WorkingSetMb), 2) : 0d;
        var finalMem = 0d;
        if (_apiProcess is { HasExited: false })
        {
            _apiProcess.Refresh();
            finalMem = Math.Round(_apiProcess.WorkingSet64 / (1024d * 1024d), 2);
            if (finalMem > peakMem) peakMem = finalMem;
        }

        var (peakConns, activeSessions) = QuerySqlServerConnectionStats();
        return new SystemResourceSnapshot(
            avgCpu,
            peakMem,
            finalMem,
            peakConns,
            activeSessions,
            $".NET {Environment.Version} | {Environment.ProcessorCount} logical cores | OS: {Environment.OSVersion}");
    }

    public double GetCurrentApiWorkingSetMb()
    {
        if (_apiProcess is null || _apiProcess.HasExited) return 0d;
        _apiProcess.Refresh();
        return Math.Round(_apiProcess.WorkingSet64 / (1024d * 1024d), 2);
    }

    public IReadOnlyList<SqlQueryStatDto> QueryTopSqlStats(int top = 12)
    {
        try
        {
            using var conn = new SqlConnection("Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT TOP (@Top)
                    qs.execution_count,
                    CAST(qs.total_elapsed_time / 1000.0 AS FLOAT) AS total_elapsed_ms,
                    CAST((qs.total_elapsed_time / 1000.0) / NULLIF(qs.execution_count, 0) AS FLOAT) AS avg_elapsed_ms,
                    CAST(qs.max_elapsed_time / 1000.0 AS FLOAT) AS max_elapsed_ms,
                    CAST((qs.total_worker_time / 1000.0) / NULLIF(qs.execution_count, 0) AS FLOAT) AS avg_worker_ms,
                    qs.total_logical_reads / NULLIF(qs.execution_count, 0) AS avg_logical_reads,
                    SUBSTRING(REPLACE(REPLACE(st.text, CHAR(13), ' '), CHAR(10), ' '), 1, 220) AS query_snippet
                FROM sys.dm_exec_query_stats qs
                CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) st
                CROSS APPLY sys.dm_exec_plan_attributes(qs.plan_handle) pa
                WHERE pa.attribute = 'dbid'
                  AND CAST(pa.value AS INT) = DB_ID(@DbName)
                  AND st.text NOT LIKE '%sys.dm_exec%'
                ORDER BY qs.total_elapsed_time DESC;
                """;
            cmd.Parameters.Add(new SqlParameter("@Top", top));
            cmd.Parameters.Add(new SqlParameter("@DbName", _databaseName));

            var results = new List<SqlQueryStatDto>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                results.Add(new SqlQueryStatDto(
                    reader.GetInt64(0),
                    Math.Round(reader.GetDouble(1), 2),
                    Math.Round(reader.GetDouble(2), 2),
                    Math.Round(reader.GetDouble(3), 2),
                    Math.Round(reader.GetDouble(4), 2),
                    reader.GetInt64(5),
                    reader.GetString(6).Trim()));
            }
            return results;
        }
        catch
        {
            return [];
        }
    }

    public async Task ResetSqlQueryPlanStatsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var conn = new SqlConnection(_connectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE;";
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        catch
        {
            // Non-fatal if permission missing
        }
    }

    private (int PeakConnections, int ActiveSessions) QuerySqlServerConnectionStats()
    {
        try
        {
            using var conn = new SqlConnection("Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT COUNT(*)
                FROM sys.dm_exec_sessions
                WHERE is_user_process = 1
                  AND database_id = DB_ID(@DbName);
                """;
            cmd.Parameters.Add(new SqlParameter("@DbName", _databaseName));
            var count = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            var peakSample = _cpuSamples.Count > 0 ? _cpuSamples.Max(s => s.SqlConnections) : count;
            return (Math.Max(count, peakSample), count);
        }
        catch
        {
            return (0, 0);
        }
    }

    private void StartResourceSampler()
    {
        _monitorCts = new CancellationTokenSource();
        var token = _monitorCts.Token;

        _monitorTask = Task.Run(async () =>
        {
            if (_apiProcess is null) return;
            var prevCpu = _apiProcess.TotalProcessorTime;
            var prevTime = DateTimeOffset.UtcNow;

            while (!token.IsCancellationRequested && !_apiProcess.HasExited)
            {
                await Task.Delay(500, token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (token.IsCancellationRequested || _apiProcess.HasExited) break;

                try
                {
                    _apiProcess.Refresh();
                    var curCpu = _apiProcess.TotalProcessorTime;
                    var curTime = DateTimeOffset.UtcNow;
                    var wallMs = Math.Max(1d, (curTime - prevTime).TotalMilliseconds);
                    var cpuMs = Math.Max(0d, (curCpu - prevCpu).TotalMilliseconds);
                    var cpuPct = (cpuMs / (wallMs * Environment.ProcessorCount)) * 100d;

                    prevCpu = curCpu;
                    prevTime = curTime;

                    var (_, activeSql) = QuerySqlServerConnectionStats();
                    _cpuSamples.Add(new ProcessMetricSample(
                        Math.Min(100d, cpuPct),
                        _apiProcess.WorkingSet64 / (1024d * 1024d),
                        activeSql));
                }
                catch
                {
                    // Ignore transient sample race
                }
            }
        }, token);
    }

    private async Task<SeededPerfState> SeedSyntheticDataAsync(
        IServiceProvider services,
        PaymentGatewayDbContext db,
        string baseUrl,
        string adminEmail,
        string adminPassword,
        string readOnlyEmail,
        string readOnlyPassword,
        string provisioningKey,
        string mockWebhookSecret,
        CancellationToken cancellationToken)
    {
        var adminUserService = services.GetRequiredService<IAdminUserService>();
        var credentialService = services.GetRequiredService<IApiCredentialService>();
        var now = DateTimeOffset.UtcNow;

        await adminUserService.CreateUserAsync(
            new CreateAdminUserRequest("Perf SuperAdmin", adminEmail, adminPassword, "SuperAdmin", MustChangePassword: false),
            "perf-seed",
            isBootstrapOnly: false,
            cancellationToken);

        await adminUserService.CreateUserAsync(
            new CreateAdminUserRequest("Perf ReadOnly", readOnlyEmail, readOnlyPassword, "ReadOnly", MustChangePassword: false),
            "perf-seed",
            isBootstrapOnly: false,
            cancellationToken);

        var usd = Currency.FromCode("USD");
        var inr = Currency.FromCode("INR");
        var merchants = new List<Merchant>();
        var allPaymentIds = new List<string>();
        var refundablePaymentIds = new List<string>();
        var refundIds = new List<string>();

        for (var i = 0; i < _config.SeedData.MerchantCount; i++)
        {
            var merchant = Merchant.Create(
                $"Perf Synthetic Merchant {i + 1:D2}",
                [usd, inr],
                now.AddDays(-(i % 20)),
                "mock",
                contactPerson: $"Perf Contact {i + 1}",
                email: $"merchant{i + 1}@perf.local",
                phone: $"+1-555-01{i:D2}",
                businessAddress: $"{100 + i} Synthetic Way",
                businessType: i % 2 == 0 ? "E-Commerce" : "SaaS");
            merchants.Add(merchant);
            db.Merchants.Add(merchant);
        }

        await db.SaveChangesAsync(cancellationToken);

        var primaryMerchant = merchants[0];
        var credResult = await credentialService.GenerateAsync(
            primaryMerchant.PublicId,
            new CreateApiCredentialRequest("perf-primary-key", GatewayScopes.All.ToArray(), Environment: "test"),
            "perf-seed",
            cancellationToken);

        for (var mIdx = 0; mIdx < merchants.Count; mIdx++)
        {
            var merchant = merchants[mIdx];
            for (var pIdx = 0; pIdx < _config.SeedData.PaymentsPerMerchant; pIdx++)
            {
                var createdAt = now.AddHours(-((mIdx * 7) + pIdx));
                var amountMinor = mIdx == 0 && pIdx < 15
                    ? 100_000_000L // Large balance for concurrent partial refund load tests
                    : 5000L + (pIdx * 250L);

                var payment = Payment.Create(
                    merchant.Id,
                    Money.Positive(amountMinor, usd),
                    "mock",
                    createdAt,
                    $"PERF-SEED-{mIdx:D2}-{pIdx:D4}");

                payment.RecordAttempt(PaymentOperationType.Create, $"{payment.PublicId}:seed", createdAt);

                if (pIdx % 5 == 0)
                {
                    payment.Fail("card_declined", "Synthetic decline", $"mock_fail_{mIdx}_{pIdx}", "failed", createdAt.AddSeconds(1));
                }
                else
                {
                    payment.Capture(amountMinor, $"mock_cap_{mIdx}_{pIdx}", "captured", createdAt.AddSeconds(1));
                    if (mIdx == 0 && pIdx < 15)
                    {
                        refundablePaymentIds.Add(payment.PublicId);
                    }

                    if (pIdx < _config.SeedData.RefundsPerMerchant)
                    {
                        var refund = payment.CreateRefund(
                            Money.Positive(1000, usd),
                            $"seed-ref-{mIdx}-{pIdx}",
                            createdAt.AddMinutes(5),
                            "Synthetic partial refund");
                        refund.MarkSucceeded($"mock_ref_{mIdx}_{pIdx}", "succeeded", createdAt.AddMinutes(6));
                        payment.ApplySucceededRefund(refund, createdAt.AddMinutes(6));
                        if (mIdx == 0)
                        {
                            refundIds.Add(refund.PublicId);
                        }
                    }
                }

                db.Payments.Add(payment);
                if (mIdx == 0)
                {
                    allPaymentIds.Add(payment.PublicId);
                }
            }

            for (var aIdx = 0; aIdx < _config.SeedData.AuditEntriesPerMerchant; aIdx++)
            {
                db.AuditEntries.Add(AuditEntry.Record(
                    actor: $"perf-actor-{mIdx}",
                    action: aIdx % 2 == 0 ? "payment.captured" : "merchant.updated",
                    resourceType: "Payment",
                    resourceId: $"res_{mIdx}_{aIdx}",
                    outcome: "success",
                    utcNow: now.AddMinutes(-aIdx * 10),
                    merchantId: merchant.Id,
                    correlationId: $"perf-seed-{mIdx}-{aIdx}"));
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        return new SeededPerfState(
            baseUrl,
            _databaseName,
            _connectionString,
            adminEmail,
            adminPassword,
            readOnlyEmail,
            readOnlyPassword,
            provisioningKey,
            mockWebhookSecret,
            primaryMerchant.PublicId,
            credResult.PlaintextApiKey,
            merchants.Select(m => m.PublicId).ToArray(),
            allPaymentIds,
            refundablePaymentIds,
            refundIds);
    }

    private static int FindFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        if (_monitorCts is not null)
        {
            await _monitorCts.CancelAsync();
            if (_monitorTask is not null)
            {
                try { await _monitorTask; } catch { }
            }
            _monitorCts.Dispose();
        }

        _adminSetupHttpClient?.Dispose();

        if (_apiProcess is not null)
        {
            try
            {
                if (!_apiProcess.HasExited)
                {
                    _apiProcess.Kill(entireProcessTree: true);
                    await _apiProcess.WaitForExitAsync();
                }
            }
            catch
            {
            }
            _apiProcess.Dispose();
        }

        SqlConnection.ClearAllPools();

        try
        {
            await using var conn = new SqlConnection("Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;");
            await conn.OpenAsync();
            var escapedDb = _databaseName.Replace("]", "]]", StringComparison.Ordinal);
            var escapedLiteral = _databaseName.Replace("'", "''", StringComparison.Ordinal);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                $"IF DB_ID(N'{escapedLiteral}') IS NOT NULL BEGIN ALTER DATABASE [{escapedDb}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{escapedDb}]; END";
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Warning: failed to drop ephemeral perf DB '{_databaseName}': {ex.Message}");
        }
    }

    private sealed record ProcessMetricSample(double CpuPercent, double WorkingSetMb, int SqlConnections);

    private sealed class PerfHostEnvironment(string contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "PaymentGateway.PerformanceTests";
        public string ContentRootPath { get; set; } = contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
