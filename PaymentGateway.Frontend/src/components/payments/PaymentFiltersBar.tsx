import type { FormEvent } from 'react';
import { Card } from '../common';
import { PAYMENT_STATUSES, type MerchantDto } from '../../types/gateway';

export interface PaymentFilterValues {
  search: string;
  status: string;
  merchantId: string;
  minAmount: string;
  maxAmount: string;
  fromUtc: string;
  toUtc: string;
  sortBy: 'createdAtUtc' | 'amount' | 'status';
  sortDirection: 'asc' | 'desc';
}

interface PaymentFiltersBarProps {
  values: PaymentFilterValues;
  isAdmin: boolean;
  merchants: MerchantDto[];
  onChange: (next: PaymentFilterValues) => void;
  onApply: (e: FormEvent) => void;
  onReset: () => void;
}

export function PaymentFiltersBar({
  values,
  isAdmin,
  merchants,
  onChange,
  onApply,
  onReset,
}: PaymentFiltersBarProps) {
  return (
    <Card title="Search & Filter Payments">
      <form className="toolbar" onSubmit={onApply}>
        <input
          type="search"
          className="input-control"
          placeholder={
            isAdmin
              ? 'Search payment ID, reference, provider ref, or merchant...'
              : 'Merchant reference'
          }
          aria-label="Search payments"
          value={values.search}
          onChange={(e) => onChange({ ...values, search: e.target.value })}
        />

        <select
          className="input-control"
          aria-label="Filter by status"
          value={values.status}
          onChange={(e) => onChange({ ...values, status: e.target.value })}
        >
          <option value="">All statuses</option>
          {PAYMENT_STATUSES.map((s) => (
            <option key={s} value={s}>
              {s}
            </option>
          ))}
        </select>

        {isAdmin && (
          <select
            className="input-control"
            aria-label="Filter by merchant"
            value={values.merchantId}
            onChange={(e) => onChange({ ...values, merchantId: e.target.value })}
          >
            <option value="">All merchants</option>
            {merchants.map((m) => (
              <option key={m.publicId} value={m.publicId}>
                {m.name} ({m.publicId})
              </option>
            ))}
          </select>
        )}

        {isAdmin && (
          <>
            <input
              type="number"
              min={0}
              step={1}
              className="input-control mono"
              placeholder="Min minor units"
              aria-label="Minimum amount minor units"
              value={values.minAmount}
              onChange={(e) => onChange({ ...values, minAmount: e.target.value })}
            />
            <input
              type="number"
              min={0}
              step={1}
              className="input-control mono"
              placeholder="Max minor units"
              aria-label="Maximum amount minor units"
              value={values.maxAmount}
              onChange={(e) => onChange({ ...values, maxAmount: e.target.value })}
            />
          </>
        )}

        <input
          type="datetime-local"
          className="input-control"
          aria-label="From UTC date"
          value={values.fromUtc}
          onChange={(e) => onChange({ ...values, fromUtc: e.target.value })}
        />

        <input
          type="datetime-local"
          className="input-control"
          aria-label="To UTC date"
          value={values.toUtc}
          onChange={(e) => onChange({ ...values, toUtc: e.target.value })}
        />

        {isAdmin && (
          <>
            <select
              className="input-control"
              aria-label="Sort payments by"
              value={values.sortBy}
              onChange={(e) =>
                onChange({
                  ...values,
                  sortBy: e.target.value as PaymentFilterValues['sortBy'],
                })
              }
            >
              <option value="createdAtUtc">Sort: Created Date</option>
              <option value="amount">Sort: Amount</option>
              <option value="status">Sort: Status</option>
            </select>

            <select
              className="input-control"
              aria-label="Sort direction"
              value={values.sortDirection}
              onChange={(e) =>
                onChange({
                  ...values,
                  sortDirection: e.target.value as 'asc' | 'desc',
                })
              }
            >
              <option value="desc">Descending</option>
              <option value="asc">Ascending</option>
            </select>
          </>
        )}

        <button type="submit" className="btn btn-primary">
          Apply
        </button>
        <button type="button" className="btn" onClick={onReset}>
          Reset
        </button>
      </form>
    </Card>
  );
}
