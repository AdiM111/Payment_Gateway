import { Link } from 'react-router-dom';
import type { DashboardRecentTransaction } from '../../services/dashboardService';
import {
  formatMinorUnits,
  formatUtcTimestamp,
  getStatusBadgeVariant,
} from '../../utils/formatters';
import { Card, EmptyState, StatusBadge } from '../common';

interface RecentTransactionsCardProps {
  transactions: DashboardRecentTransaction[];
  canReadPayments: boolean;
  isAdmin: boolean;
  loading: boolean;
}

export function RecentTransactionsCard({
  transactions,
  canReadPayments,
  isAdmin,
  loading,
}: RecentTransactionsCardProps) {
  const hasAccess = isAdmin || canReadPayments;

  return (
    <Card
      title="Recent Transactions"
      action={
        <Link to="/admin/payments" className="btn btn-secondary">
          View all
        </Link>
      }
    >
      {!hasAccess ? (
        <EmptyState
          title="Payment session required"
          description="Sign in as an authorized Admin user or Merchant API credential with payments:read scope to inspect recent payments."
          badgeText="Permission required"
        />
      ) : loading && transactions.length === 0 ? (
        <div className="skeleton" style={{ width: '100%', height: '140px' }} />
      ) : transactions.length === 0 ? (
        <EmptyState
          title="No recent transactions"
          description="No payments matched the selected UTC date range."
          badgeText="Empty"
        />
      ) : (
        <div className="table-wrapper">
          <table className="data-table">
            <thead>
              <tr>
                <th>Payment ID</th>
                <th>Merchant</th>
                <th>Amount</th>
                <th>Currency</th>
                <th>Status</th>
                <th>Created (UTC)</th>
                <th>Action</th>
              </tr>
            </thead>
            <tbody>
              {transactions.map((payment) => (
                <tr key={payment.publicId}>
                  <td className="mono">{payment.publicId}</td>
                  <td>{payment.merchantName ?? payment.merchantPublicId ?? 'Current Merchant'}</td>
                  <td>{formatMinorUnits(payment.amount, payment.currency)}</td>
                  <td>{payment.currency}</td>
                  <td>
                    <StatusBadge
                      label={payment.status}
                      variant={getStatusBadgeVariant(payment.status)}
                    />
                  </td>
                  <td>{formatUtcTimestamp(payment.createdAtUtc)}</td>
                  <td>
                    <Link
                      to={`/admin/payments/${payment.publicId}`}
                      className="btn btn-secondary"
                    >
                      Details
                    </Link>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </Card>
  );
}
