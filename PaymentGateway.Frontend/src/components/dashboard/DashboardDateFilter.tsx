import { useState } from 'react';
import { Calendar } from 'lucide-react';
import {
  computePresetDateRange,
  validateCustomDateRange,
  type DatePreset,
  type DateRangeSelection,
} from '../../utils/dashboardAnalytics';

interface DashboardDateFilterProps {
  value: DateRangeSelection;
  onChange: (next: DateRangeSelection) => void;
}

const PRESETS: { id: Exclude<DatePreset, 'custom'>; label: string }[] = [
  { id: 'today', label: 'Today' },
  { id: '7d', label: 'Last 7 Days' },
  { id: '30d', label: 'Last 30 Days' },
  { id: '90d', label: 'Last 90 Days' },
];

export function DashboardDateFilter({ value, onChange }: DashboardDateFilterProps) {
  const [draftStart, setDraftStart] = useState(value.customStart);
  const [draftEnd, setDraftEnd] = useState(value.customEnd);
  const [validationError, setValidationError] = useState<string | null>(null);

  const selectPreset = (preset: Exclude<DatePreset, 'custom'>) => {
    setValidationError(null);
    const computed = computePresetDateRange(preset);
    setDraftStart(computed.customStart);
    setDraftEnd(computed.customEnd);
    onChange({
      preset,
      ...computed,
    });
  };

  const applyCustomRange = () => {
    const result = validateCustomDateRange(draftStart, draftEnd);
    if (!result.valid) {
      setValidationError(result.error);
      return;
    }

    setValidationError(null);
    onChange({
      preset: 'custom',
      fromUtc: result.fromUtc,
      toUtc: result.toUtc,
      customStart: draftStart,
      customEnd: draftEnd,
    });
  };

  return (
    <section className="card" aria-label="Dashboard date filters">
      <div className="card-body">
        <div className="filter-bar">
          <div className="row-actions" role="group" aria-label="Date range presets">
            <Calendar size={16} color="var(--text-muted)" />
            {PRESETS.map((preset) => (
              <button
                key={preset.id}
                type="button"
                className={`btn btn-sm ${value.preset === preset.id ? 'btn-primary' : ''}`}
                onClick={() => selectPreset(preset.id)}
              >
                {preset.label}
              </button>
            ))}
            <button
              type="button"
              className={`btn btn-sm ${value.preset === 'custom' ? 'btn-primary' : ''}`}
              onClick={() =>
                onChange({
                  ...value,
                  preset: 'custom',
                })
              }
            >
              Custom Range
            </button>
          </div>

          <div className="row-actions">
            <label className="inline-date-field">
              <span>From (UTC)</span>
              <input
                type="date"
                className="input-control"
                aria-label="Custom start date"
                value={draftStart}
                onChange={(e) => setDraftStart(e.target.value)}
              />
            </label>
            <label className="inline-date-field">
              <span>To (UTC)</span>
              <input
                type="date"
                className="input-control"
                aria-label="Custom end date"
                value={draftEnd}
                onChange={(e) => setDraftEnd(e.target.value)}
              />
            </label>
            <button type="button" className="btn btn-sm btn-primary" onClick={applyCustomRange}>
              Apply Dates
            </button>
          </div>
        </div>

        {validationError && (
          <p role="alert" style={{ margin: '10px 0 0', color: 'var(--danger-text)', fontSize: '0.84rem' }}>
            {validationError}
          </p>
        )}
      </div>
    </section>
  );
}
