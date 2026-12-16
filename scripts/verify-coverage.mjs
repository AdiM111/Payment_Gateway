import fs from 'node:fs';
import path from 'node:path';

const rootDir = process.cwd();
const testResultsDir = path.join(rootDir, 'TestResults', 'coverage');
const frontendSummaryPath = path.join(rootDir, 'PaymentGateway.Frontend', 'coverage', 'coverage-summary.json');

const enforceThresholds = process.argv.includes('--check');

const DEFAULT_THRESHOLDS = {
  'PaymentGateway.Domain': 65,
  'PaymentGateway.Application': 85,
  'PaymentGateway.Infrastructure': 70,
  'PaymentGateway.API': 80,
  Frontend: 65,
};

function findCoberturaFiles(dir) {
  const results = [];
  if (!fs.existsSync(dir)) return results;
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      results.push(...findCoberturaFiles(full));
    } else if (entry.isFile() && entry.name === 'coverage.cobertura.xml') {
      results.push(full);
    }
  }
  return results;
}

/**
 * Computes union line coverage per target assembly across multiple Cobertura XML outputs
 * so unit + integration tests combine accurately without double-counting lines.
 */
function aggregateBackendCoverage(xmlFiles) {
  const assemblies = new Map();
  const packageRegex = /<package\s+name="([^"]+)"[^>]*>([\s\S]*?)<\/package>/g;
  const classRegex = /<class\s+[^>]*filename="([^"]+)"[^>]*>([\s\S]*?)<\/class>/g;
  const lineRegex = /<line\s+number="(\d+)"\s+hits="(\d+)"/g;

  for (const file of xmlFiles) {
    const xml = fs.readFileSync(file, 'utf8');
    let pkgMatch;
    while ((pkgMatch = packageRegex.exec(xml)) !== null) {
      const pkgName = pkgMatch[1];
      if (!(pkgName in DEFAULT_THRESHOLDS)) continue;

      if (!assemblies.has(pkgName)) {
        assemblies.set(pkgName, new Map());
      }
      const lineMap = assemblies.get(pkgName);

      const pkgBody = pkgMatch[2];
      let clsMatch;
      classRegex.lastIndex = 0;
      while ((clsMatch = classRegex.exec(pkgBody)) !== null) {
        const filename = clsMatch[1].replace(/\\/g, '/');
        if (filename.includes('/Migrations/')) continue;

        const clsBody = clsMatch[2];
        let lnMatch;
        lineRegex.lastIndex = 0;
        while ((lnMatch = lineRegex.exec(clsBody)) !== null) {
          const key = `${filename}:${lnMatch[1]}`;
          const hits = Number.parseInt(lnMatch[2], 10);
          const prev = lineMap.get(key) ?? 0;
          if (hits > prev || !lineMap.has(key)) {
            lineMap.set(key, hits);
          }
        }
      }
    }
  }

  const summary = {};
  for (const pkgName of Object.keys(DEFAULT_THRESHOLDS)) {
    if (pkgName === 'Frontend') continue;
    const lineMap = assemblies.get(pkgName);
    if (!lineMap || lineMap.size === 0) {
      summary[pkgName] = { covered: 0, total: 0, pct: 0 };
      continue;
    }

    let covered = 0;
    for (const hits of lineMap.values()) {
      if (hits > 0) covered++;
    }
    const total = lineMap.size;
    summary[pkgName] = {
      covered,
      total,
      pct: Number(((covered / total) * 100).toFixed(2)),
    };
  }
  return summary;
}

const xmlFiles = findCoberturaFiles(testResultsDir);
const backendSummary = aggregateBackendCoverage(xmlFiles);

let frontendSummary = { covered: 0, total: 0, pct: 0 };
if (fs.existsSync(frontendSummaryPath)) {
  const json = JSON.parse(fs.readFileSync(frontendSummaryPath, 'utf8'));
  const lines = json?.total?.lines;
  if (lines) {
    frontendSummary = {
      covered: lines.covered ?? 0,
      total: lines.total ?? 0,
      pct: Number((lines.pct ?? 0).toFixed(2)),
    };
  }
}

const combined = {
  ...backendSummary,
  Frontend: frontendSummary,
};

console.log('\n=== Payment Gateway Phase 7.16 Code Coverage Report ===');
console.log('Module                        | Covered / Total | Line %   | Threshold | Status');
console.log('------------------------------|-----------------|----------|-----------|-------');

let failed = false;
for (const [name, metrics] of Object.entries(combined)) {
  const threshold = DEFAULT_THRESHOLDS[name];
  const passed = metrics.total > 0 && metrics.pct >= threshold;
  if (!passed) failed = true;
  const colName = name.padEnd(29, ' ');
  const colCounts = `${metrics.covered}/${metrics.total}`.padEnd(15, ' ');
  const colPct = `${metrics.pct.toFixed(2)}%`.padEnd(8, ' ');
  const colThresh = `${threshold}%`.padEnd(9, ' ');
  console.log(`${colName} | ${colCounts} | ${colPct} | ${colThresh} | ${passed ? 'PASS' : 'FAIL'}`);
}
console.log('');

if (enforceThresholds && failed) {
  console.error('Coverage quality gate FAILED: one or more modules did not meet thresholds.');
  process.exit(1);
}
