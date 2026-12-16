import { execFileSync, spawn } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

const frontendDir = path.resolve(import.meta.dirname, '..');
const repoRoot = path.resolve(frontendDir, '..');
const stateFile = path.join(frontendDir, 'test-results', '.e2e-state.json');

const E2E_API_PORT = 5095;
const E2E_UI_PORT = 4173;
const E2E_API_URL = `http://127.0.0.1:${E2E_API_PORT}`;
const E2E_UI_URL = `http://127.0.0.1:${E2E_UI_PORT}`;

function buildDbConnectionString(dbName: string): string {
  const baseTemplate = process.env.E2E_SQL_CONNECTION_TEMPLATE;
  if (baseTemplate && baseTemplate.includes('{DB}')) {
    return baseTemplate.replaceAll('{DB}', dbName);
  }
  return `Server=localhost;Database=${dbName};Integrated Security=True;TrustServerCertificate=True;`;
}

async function waitForHttp(url: string, label: string, timeoutMs = 45_000): Promise<void> {
  const start = Date.now();
  while (Date.now() - start < timeoutMs) {
    try {
      const resp = await fetch(url);
      if (resp.ok) return;
    } catch {
      // Server still booting
    }
    await new Promise((r) => setTimeout(r, 500));
  }
  throw new Error(`Timed out waiting for ${label} at ${url}`);
}

export default async function globalSetup(): Promise<void> {
  fs.mkdirSync(path.join(frontendDir, 'test-results'), { recursive: true });

  const dbName = `PaymentGatewayDb_PlaywrightE2E_${Date.now()}`;
  const connectionString = buildDbConnectionString(dbName);
  const configuration = process.env.CI ? 'Release' : 'Debug';

  // Apply EF Core migrations to the isolated E2E test database via env override cleanly without shell escaping issues
  execFileSync(
    'dotnet',
    [
      'ef',
      'database',
      'update',
      '--project',
      'src/PaymentGateway.Infrastructure',
      '--startup-project',
      'src/PaymentGateway.API',
      '--configuration',
      configuration,
      '--no-build',
    ],
    {
      cwd: repoRoot,
      env: {
        ...process.env,
        ASPNETCORE_ENVIRONMENT: 'Development',
        ConnectionStrings__Payments: connectionString,
      },
      stdio: 'inherit',
    },
  );

  const apiLogPath = path.join(frontendDir, 'test-results', 'e2e-api.log');
  const uiLogPath = path.join(frontendDir, 'test-results', 'e2e-ui.log');
  const apiOut = fs.openSync(apiLogPath, 'w');
  const uiOut = fs.openSync(uiLogPath, 'w');

  const apiProc = spawn(
    'dotnet',
    [
      'run',
      '--project',
      'src/PaymentGateway.API',
      '--configuration',
      configuration,
      '--no-build',
      '--no-launch-profile',
      '--urls',
      E2E_API_URL,
    ],
    {
      cwd: repoRoot,
      env: {
        ...process.env,
        ASPNETCORE_ENVIRONMENT: 'Development',
        ConnectionStrings__Payments: connectionString,
        Jwt__SigningKey: 'Playwright-E2E-Test-Jwt-Signing-Key-Min32Bytes!',
        Cors__AllowedOrigins__0: E2E_UI_URL,
        DevSeedAdmin__Enabled: 'true',
        DevSeedAdmin__FullName: 'E2E Local SuperAdmin',
        DevSeedAdmin__Email: process.env.E2E_ADMIN_EMAIL ?? 'e2e.superadmin@gateway.test',
        DevSeedAdmin__Password: process.env.E2E_ADMIN_PASSWORD ?? 'E2e_Synthetic_Test_Pass!99',
        Providers__Mock__DefaultOutcome: 'Captured',
        Providers__Mock__DefaultRefundOutcome: 'Succeeded',
        Webhooks__Outbound__RequireHttps: 'false',
        Email__Provider: 'DevelopmentLog',
        RateLimiting__MfaVerify__PermitLimit: '200',
        RateLimiting__AuthLogin__PermitLimit: '200',
      },
      stdio: ['ignore', apiOut, apiOut],
    },
  );

  const viteCli = path.join(frontendDir, 'node_modules', 'vite', 'bin', 'vite.js');
  const uiProc = spawn(
    process.execPath,
    [viteCli, '--host', '127.0.0.1', '--port', String(E2E_UI_PORT), '--strictPort'],
    {
      cwd: frontendDir,
      env: {
        ...process.env,
        VITE_API_BASE_URL: E2E_API_URL,
        VITE_APP_ENV: 'e2e-test',
      },
      stdio: ['ignore', uiOut, uiOut],
    },
  );

  fs.writeFileSync(
    stateFile,
    JSON.stringify(
      {
        dbName,
        connectionString,
        configuration,
        apiPid: apiProc.pid,
        uiPid: uiProc.pid,
      },
      null,
      2,
    ),
  );

  await waitForHttp(`${E2E_API_URL}/health/ready`, 'PaymentGateway.API E2E');
  await waitForHttp(E2E_UI_URL, 'Frontend Vite E2E');
}
