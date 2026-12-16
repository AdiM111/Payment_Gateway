import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

const frontendDir = path.resolve(import.meta.dirname, '..');
const repoRoot = path.resolve(frontendDir, '..');
const stateFile = path.join(frontendDir, 'test-results', '.e2e-state.json');

function killProcessTree(pid: number | undefined): void {
  if (!pid) return;
  try {
    if (process.platform === 'win32') {
      execFileSync('taskkill', ['/PID', String(pid), '/T', '/F'], { stdio: 'ignore' });
    } else {
      process.kill(pid, 'SIGTERM');
    }
  } catch {
    // Already exited
  }
}

export default async function globalTeardown(): Promise<void> {
  if (!fs.existsSync(stateFile)) return;
  const state = JSON.parse(fs.readFileSync(stateFile, 'utf8')) as {
    connectionString?: string;
    configuration?: string;
    apiPid?: number;
    uiPid?: number;
  };

  killProcessTree(state.uiPid);
  killProcessTree(state.apiPid);

  if (state.connectionString) {
    try {
      execFileSync(
        'dotnet',
        [
          'ef',
          'database',
          'drop',
          '--force',
          '--project',
          'src/PaymentGateway.Infrastructure',
          '--startup-project',
          'src/PaymentGateway.API',
          '--configuration',
          state.configuration ?? 'Debug',
          '--no-build',
        ],
        {
          cwd: repoRoot,
          env: {
            ...process.env,
            ASPNETCORE_ENVIRONMENT: 'Development',
            ConnectionStrings__Payments: state.connectionString,
          },
          stdio: 'ignore',
        },
      );
    } catch {
      // Ignore cleanup errors if DB creation never completed
    }
  }

  try {
    fs.unlinkSync(stateFile);
  } catch {
    // Ignore
  }
}
