const ZERO_DECIMAL_CURRENCIES = new Set([
  'BIF', 'CLP', 'DJF', 'GNF', 'ISK', 'JPY', 'KMF', 'KRW',
  'PYG', 'RWF', 'UGX', 'VND', 'VUV', 'XAF', 'XOF', 'XPF',
]);

const THREE_DECIMAL_CURRENCIES = new Set([
  'BHD', 'IQD', 'JOD', 'KWD', 'LYD', 'OMR', 'TND',
]);

export function getCurrencyExponent(currencyCode: string): number {
  const code = currencyCode.trim().toUpperCase();
  if (ZERO_DECIMAL_CURRENCIES.has(code)) return 0;
  if (THREE_DECIMAL_CURRENCIES.has(code)) return 3;
  return 2;
}

export function formatMinorUnits(minorUnits: number, currencyCode: string): string {
  const code = currencyCode.trim().toUpperCase();
  const exponent = getCurrencyExponent(code);
  const majorValue = minorUnits / Math.pow(10, exponent);

  try {
    return new Intl.NumberFormat('en-US', {
      style: 'currency',
      currency: code,
      minimumFractionDigits: exponent,
      maximumFractionDigits: exponent,
    }).format(majorValue);
  } catch {
    return `${majorValue.toFixed(exponent)} ${code}`;
  }
}

export function formatUtcTimestamp(isoString: string | null | undefined): string {
  if (!isoString) return '—';
  const date = new Date(isoString);
  if (Number.isNaN(date.getTime())) return isoString;
  return date.toLocaleString('en-US', {
    year: 'numeric',
    month: 'short',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
    hour12: false,
    timeZone: 'UTC',
  }) + ' UTC';
}

export type BadgeVariant = 'success' | 'warning' | 'danger' | 'neutral';

export function getStatusBadgeVariant(status: string): BadgeVariant {
  switch (status.toLowerCase()) {
    case 'active':
    case 'authorized':
    case 'captured':
    case 'succeeded':
    case 'healthy':
    case 'reconciled':
      return 'success';
    case 'pending':
    case 'processing':
    case 'requiresaction':
    case 'retrying':
    case 'partiallyrefunded':
    case 'created':
    case 'initiated':
    case 'degraded':
    case 'stale':
    case 'mismatch':
      return 'warning';
    case 'failed':
    case 'suspended':
    case 'closed':
    case 'cancelled':
    case 'disabled':
    case 'paused':
    case 'deadlettered':
    case 'unhealthy':
    case 'revoked':
    case 'expired':
    case 'unknown':
      return 'danger';
    case 'unavailable':
      return 'neutral';
    default:
      return 'neutral';
  }
}
