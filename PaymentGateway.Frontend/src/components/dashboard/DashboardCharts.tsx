import {
  Area,
  AreaChart,
  Bar,
  BarChart,
  CartesianGrid,
  Cell,
  Legend,
  Line,
  LineChart,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import { Card, EmptyState } from '../common';
import type {
  DailyAnalyticsPoint,
  StatusDistributionPoint,
} from '../../utils/dashboardAnalytics';

interface DashboardChartsProps {
  canReadPayments: boolean;
  currencies: string[];
  selectedCurrency: string;
  onSelectCurrency: (currency: string) => void;
  dailySeries: DailyAnalyticsPoint[];
  statusDistribution: StatusDistributionPoint[];
}

export function DashboardCharts({
  canReadPayments,
  currencies,
  selectedCurrency,
  onSelectCurrency,
  dailySeries,
  statusDistribution,
}: DashboardChartsProps) {
  if (!canReadPayments) {
    return (
      <Card title="Payment & Refund Analytics">
        <EmptyState
          title="Merchant payment session required for charts"
          description="Connect a Merchant API Key with 'payments:read' (or implement GET /api/v1/admin/dashboard/analytics) to visualize daily volume, success/failure trends, status distribution, attempts, and refunds."
          badgeText="Merchant API"
        />
      </Card>
    );
  }

  const currencySelector =
    currencies.length > 0 ? (
      <select
        className="input-control"
        aria-label="Analytics currency"
        value={selectedCurrency}
        onChange={(e) => onSelectCurrency(e.target.value)}
      >
        {currencies.map((c) => (
          <option key={c} value={c}>
            {c}
          </option>
        ))}
      </select>
    ) : undefined;

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <div className="two-col-grid">
        <Card title={`Daily Payment Volume (${selectedCurrency})`} action={currencySelector}>
          {dailySeries.length === 0 ? (
            <EmptyState
              title="No daily volume data"
              description="No captured payments found in the selected UTC date range."
              badgeText="Empty"
            />
          ) : (
            <div style={{ width: '100%', height: 240 }}>
              <ResponsiveContainer>
                <AreaChart data={dailySeries}>
                  <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
                  <XAxis dataKey="date" fontSize={12} />
                  <YAxis fontSize={12} />
                  <Tooltip />
                  <Area
                    type="monotone"
                    dataKey="volumeMajor"
                    name={`Captured (${selectedCurrency})`}
                    stroke="#1d4ed8"
                    fill="#dbeafe"
                    strokeWidth={2}
                  />
                </AreaChart>
              </ResponsiveContainer>
            </div>
          )}
        </Card>

        <Card title="Successful vs Failed Payments">
          {dailySeries.length === 0 ? (
            <EmptyState
              title="No payment outcomes"
              description="No payments recorded for this period."
              badgeText="Empty"
            />
          ) : (
            <div style={{ width: '100%', height: 240 }}>
              <ResponsiveContainer>
                <BarChart data={dailySeries}>
                  <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
                  <XAxis dataKey="date" fontSize={12} />
                  <YAxis allowDecimals={false} fontSize={12} />
                  <Tooltip />
                  <Legend />
                  <Bar dataKey="successful" name="Successful" fill="#16a34a" radius={[4, 4, 0, 0]} />
                  <Bar dataKey="failed" name="Failed" fill="#dc2626" radius={[4, 4, 0, 0]} />
                  <Bar dataKey="pending" name="Pending" fill="#d97706" radius={[4, 4, 0, 0]} />
                </BarChart>
              </ResponsiveContainer>
            </div>
          )}
        </Card>
      </div>

      <div className="two-col-grid">
        <Card title="Payment Status Distribution">
          {statusDistribution.length === 0 ? (
            <EmptyState
              title="No status distribution"
              description="No payments available to categorize by status."
              badgeText="Empty"
            />
          ) : (
            <div style={{ width: '100%', height: 240 }}>
              <ResponsiveContainer>
                <BarChart data={statusDistribution}>
                  <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
                  <XAxis dataKey="status" fontSize={11} />
                  <YAxis allowDecimals={false} fontSize={12} />
                  <Tooltip />
                  <Bar dataKey="count" name="Payments" radius={[6, 6, 0, 0]}>
                    {statusDistribution.map((entry) => (
                      <Cell key={entry.status} fill={entry.color} />
                    ))}
                  </Bar>
                </BarChart>
              </ResponsiveContainer>
            </div>
          )}
        </Card>

        <Card title="Transaction Attempt Trends">
          {dailySeries.length === 0 ? (
            <EmptyState
              title="No attempt trend data"
              description="No provider attempts recorded in this period."
              badgeText="Empty"
            />
          ) : (
            <div style={{ width: '100%', height: 240 }}>
              <ResponsiveContainer>
                <LineChart data={dailySeries}>
                  <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
                  <XAxis dataKey="date" fontSize={12} />
                  <YAxis allowDecimals={false} fontSize={12} />
                  <Tooltip />
                  <Legend />
                  <Line
                    type="monotone"
                    dataKey="attemptsSucceeded"
                    name="Succeeded Attempts"
                    stroke="#16a34a"
                    strokeWidth={2}
                  />
                  <Line
                    type="monotone"
                    dataKey="attemptsFailed"
                    name="Failed Attempts"
                    stroke="#dc2626"
                    strokeWidth={2}
                  />
                </LineChart>
              </ResponsiveContainer>
            </div>
          )}
        </Card>
      </div>

      <Card title={`Refund Trends (${selectedCurrency} Refunded Volume)`}>
        {dailySeries.length === 0 ? (
          <EmptyState
            title="No refund trend data"
            description="No refunded payment volume recorded in this date window."
            badgeText="Empty"
          />
        ) : (
          <div style={{ width: '100%', height: 220 }}>
            <ResponsiveContainer>
              <BarChart data={dailySeries}>
                <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
                <XAxis dataKey="date" fontSize={12} />
                <YAxis fontSize={12} />
                <Tooltip />
                <Legend />
                <Bar
                  dataKey="refundMajor"
                  name={`Refunded (${selectedCurrency})`}
                  fill="#7c3aed"
                  radius={[4, 4, 0, 0]}
                />
                <Bar
                  dataKey="refundedPayments"
                  name="Refunded Payment Count"
                  fill="#6366f1"
                  radius={[4, 4, 0, 0]}
                />
              </BarChart>
            </ResponsiveContainer>
          </div>
        )}
      </Card>
    </div>
  );
}
