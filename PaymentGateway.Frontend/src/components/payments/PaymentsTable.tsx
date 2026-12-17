import { memo } from 'react';
import { Eye } from 'lucide-react';
import {
  DataTableShell,
  EmptyState,
  StatusBadge,
} from '../common';
import {
  formatMinorUnits,
  formatUtcTimestamp,
  getStatusBadgeVariant,
} from '../../utils/formatters';

export interface UnifiedPaymentRow {
  publicId: string;
  merchantPublicId?: string;
  merchantName: string;
  merchantReference: string | null;
  amount: number;
  currency: string;
  status: string;
  provider: string;
  providerReference: string | null;
  createdAtUtc: string;
  updatedAtUtc: string | null;
  isSimulatedProvider: boolean;
}

interface PaymentsTableProps {
  rows: UnifiedPaymentRow[];
  loading: boolean;
  onViewDetails: (paymentId: string) => void;
}

export const PaymentsTable = memo(function PaymentsTable({ rows, loading, onViewDetails }: PaymentsTableProps) {
  if (loading) {
    return (
      <div className="stack-form" aria-busy="true" aria-label="Loading payments">
        {Array.from({ length: 4 }).map((_, idx) => (
          <div key={idx} className="skeleton-card">
            <div className="skeleton-line skeleton-medium" />
            <div className="skeleton-line skeleton-short" />
          </div>
        ))}
      </div>
    );
  }

  if (rows.length === 0) {
    return (
      <EmptyState
        title="No payments found"
        badgeText="0 results"
        description="No payment records match the active search, status, merchant, amount, or date filters."
      />
    );
  }

  return (
    <DataTableShell
      columns={[
        'Payment ID',
        'Merchant Name',
        'Amount',
        'Currency',
        'Status',
        'Provider Ref',
        'Created (UTC)',
        'Updated (UTC)',
        'Actions',
      ]}
    >
      {rows.map((p) => (
        <tr key={p.publicId}>
          <td>
            <div className="mono">{p.publicId}</div>
            {p.merchantReference && <div className="text-muted">Ref: {p.merchantReference}</div>}
          </td>
          <td>
            <div>{p.merchantName}</div>
            {p.merchantPublicId && <div className="mono text-muted">{p.merchantPublicId}</div>}
          </td>
          <td className="mono">{formatMinorUnits(p.amount, p.currency)}</td>
          <td className="mono">{p.currency}</td>
          <td>
            <StatusBadge label={p.status} variant={getStatusBadgeVariant(p.status)} />
          </td>
          <td className="mono">
            {p.providerReference ?? '—'}
            {p.isSimulatedProvider && (
              <span style={{ marginLeft: '6px' }}>
                <StatusBadge label="Simulated" variant="neutral" />
              </span>
            )}
          </td>
          <td>{formatUtcTimestamp(p.createdAtUtc)}</td>
          <td>{formatUtcTimestamp(p.updatedAtUtc)}</td>
          <td>
            <button
              type="button"
              className="btn btn-sm"
              onClick={() => onViewDetails(p.publicId)}
            >
              <Eye size={13} />
              <span>View Details</span>
            </button>
          </td>
        </tr>
      ))}
    </DataTableShell>
  );
});
