import { useState } from 'react';
import { Eye } from 'lucide-react';
import {
  Card,
  DataTableShell,
  EmptyState,
  Modal,
  StatusBadge,
} from '../common';
import type { PaymentDto } from '../../types/gateway';
import {
  formatMinorUnits,
  formatUtcTimestamp,
  getStatusBadgeVariant,
} from '../../utils/formatters';

interface RecentTransactionsCardProps {
  payments: PaymentDto[];
  canReadPayments: boolean;
  merchantName?: string;
}

export function RecentTransactionsCard({
  payments,
  canReadPayments,
  merchantName,
}: RecentTransactionsCardProps) {
  const [selectedPayment, setSelectedPayment] = useState<PaymentDto | null>(null);

  const recentPayments = [...payments]
    .sort((a, b) => new Date(b.createdAtUtc).getTime() - new Date(a.createdAtUtc).getTime())
    .slice(0, 8);

  return (
    <>
      <Card title="Recent Transactions">
        {!canReadPayments ? (
          <EmptyState
            title="Connect a Merchant Key to view recent transactions"
            description="Recent payments are fetched from GET /api/v1/payments. Cross-merchant listing awaits GET /api/v1/admin/payments."
            badgeText="Merchant API"
          />
        ) : recentPayments.length === 0 ? (
          <EmptyState
            title="No transactions in selected date range"
            description="No payment records returned from the backend for this UTC window."
            badgeText="Empty"
          />
        ) : (
          <DataTableShell
            columns={[
              'Payment ID',
              'Merchant',
              'Amount',
              'Currency',
              'Status',
              'Created Date (UTC)',
              'Action',
            ]}
          >
            {recentPayments.map((payment) => (
              <tr key={payment.publicId}>
                <td className="mono">{payment.publicId}</td>
                <td>{merchantName ?? payment.merchantReference ?? 'Authenticated Merchant'}</td>
                <td className="mono">{formatMinorUnits(payment.amount, payment.currency)}</td>
                <td className="mono">{payment.currency}</td>
                <td>
                  <StatusBadge
                    label={payment.status}
                    variant={getStatusBadgeVariant(payment.status)}
                  />
                </td>
                <td>{formatUtcTimestamp(payment.createdAtUtc)}</td>
                <td>
                  <button
                    type="button"
                    className="btn btn-sm"
                    onClick={() => setSelectedPayment(payment)}
                  >
                    <Eye size={13} />
                    View Details
                  </button>
                </td>
              </tr>
            ))}
          </DataTableShell>
        )}
      </Card>

      <Modal
        open={selectedPayment !== null}
        title={selectedPayment ? `Transaction Details · ${selectedPayment.publicId}` : ''}
        onClose={() => setSelectedPayment(null)}
      >
        {selectedPayment && (
          <div className="stack-form">
            <div className="detail-grid">
              <div>
                <span className="text-muted">Payment ID</span>
                <div className="mono">{selectedPayment.publicId}</div>
              </div>
              <div>
                <span className="text-muted">Merchant Reference</span>
                <div>{selectedPayment.merchantReference ?? '—'}</div>
              </div>
              <div>
                <span className="text-muted">Status</span>
                <div>
                  <StatusBadge
                    label={selectedPayment.status}
                    variant={getStatusBadgeVariant(selectedPayment.status)}
                  />
                </div>
              </div>
              <div>
                <span className="text-muted">Amount</span>
                <div className="mono">
                  {formatMinorUnits(selectedPayment.amount, selectedPayment.currency)}
                </div>
              </div>
              <div>
                <span className="text-muted">Captured</span>
                <div className="mono">
                  {formatMinorUnits(selectedPayment.capturedAmount, selectedPayment.currency)}
                </div>
              </div>
              <div>
                <span className="text-muted">Refunded</span>
                <div className="mono">
                  {formatMinorUnits(selectedPayment.refundedAmount, selectedPayment.currency)}
                </div>
              </div>
              <div>
                <span className="text-muted">Provider</span>
                <div>
                  {selectedPayment.provider} ({selectedPayment.providerStatus ?? 'n/a'})
                </div>
              </div>
              <div>
                <span className="text-muted">Created (UTC)</span>
                <div>{formatUtcTimestamp(selectedPayment.createdAtUtc)}</div>
              </div>
            </div>

            {selectedPayment.attempts.length > 0 && (
              <div>
                <h3 className="card-title" style={{ marginBottom: '8px' }}>
                  Provider Attempts ({selectedPayment.attempts.length})
                </h3>
                <DataTableShell columns={['#', 'Operation', 'Status', 'Provider Ref']}>
                  {selectedPayment.attempts.map((a) => (
                    <tr key={a.publicId}>
                      <td className="mono">{a.attemptNumber}</td>
                      <td>{a.operation}</td>
                      <td>
                        <StatusBadge
                          label={a.status}
                          variant={getStatusBadgeVariant(a.status)}
                        />
                      </td>
                      <td className="mono">{a.providerReference ?? '—'}</td>
                    </tr>
                  ))}
                </DataTableShell>
              </div>
            )}
          </div>
        )}
      </Modal>
    </>
  );
}
