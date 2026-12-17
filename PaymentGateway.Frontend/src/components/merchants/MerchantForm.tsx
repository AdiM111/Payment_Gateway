import { useState, type FormEvent } from 'react';
import { ErrorBanner } from '../common';
import type { CreateMerchantRequest } from '../../types/gateway';
import {
  EMPTY_MERCHANT_FORM,
  validateAndBuildMerchantRequest,
  type MerchantFormValues,
} from '../../utils/merchantValidation';

interface MerchantFormProps {
  initialValues?: MerchantFormValues;
  submitLabel: string;
  submitting: boolean;
  apiError?: string | null;
  disabled?: boolean;
  onSubmit: (payload: CreateMerchantRequest) => Promise<void>;
  onCancel: () => void;
}

export function MerchantForm({
  initialValues = EMPTY_MERCHANT_FORM,
  submitLabel,
  submitting,
  apiError,
  disabled = false,
  onSubmit,
  onCancel,
}: MerchantFormProps) {
  const [values, setValues] = useState<MerchantFormValues>(initialValues);
  const [validationError, setValidationError] = useState<string | null>(null);

  const handleFormSubmit = async (e: FormEvent) => {
    e.preventDefault();
    setValidationError(null);

    const validated = validateAndBuildMerchantRequest(values);
    if (!validated.valid) {
      setValidationError(validated.error);
      return;
    }

    await onSubmit(validated.payload);
  };

  const displayError = validationError || apiError;

  return (
    <form onSubmit={handleFormSubmit} className="stack-form" noValidate>
      {displayError && <ErrorBanner title="Merchant validation error" message={displayError} />}

      <div className="two-col-grid">
        <div className="form-field">
          <label htmlFor="m-name">Merchant Name</label>
          <input
            id="m-name"
            className="input-control"
            required
            maxLength={200}
            disabled={disabled || submitting}
            value={values.name}
            onChange={(e) => setValues({ ...values, name: e.target.value })}
            placeholder="Acme Commerce"
          />
        </div>

        <div className="form-field">
          <label htmlFor="m-btype">Business Type (optional)</label>
          <input
            id="m-btype"
            className="input-control"
            maxLength={100}
            disabled={disabled || submitting}
            value={values.businessType ?? ''}
            onChange={(e) => setValues({ ...values, businessType: e.target.value })}
            placeholder="E-Commerce, SaaS, Marketplace"
          />
        </div>
      </div>

      <div className="two-col-grid">
        <div className="form-field">
          <label htmlFor="m-contact">Contact Person (optional)</label>
          <input
            id="m-contact"
            className="input-control"
            maxLength={150}
            disabled={disabled || submitting}
            value={values.contactPerson ?? ''}
            onChange={(e) => setValues({ ...values, contactPerson: e.target.value })}
            placeholder="Jane Doe"
          />
        </div>

        <div className="form-field">
          <label htmlFor="m-email">Contact Email (optional)</label>
          <input
            id="m-email"
            type="email"
            className="input-control"
            maxLength={254}
            disabled={disabled || submitting}
            value={values.email ?? ''}
            onChange={(e) => setValues({ ...values, email: e.target.value })}
            placeholder="ops@acmecommerce.com"
          />
        </div>
      </div>

      <div className="two-col-grid">
        <div className="form-field">
          <label htmlFor="m-phone">Phone (optional)</label>
          <input
            id="m-phone"
            type="tel"
            className="input-control"
            maxLength={32}
            disabled={disabled || submitting}
            value={values.phone ?? ''}
            onChange={(e) => setValues({ ...values, phone: e.target.value })}
            placeholder="+1 555 010 9900"
          />
        </div>

        <div className="form-field">
          <label htmlFor="m-address">Business Address (optional)</label>
          <input
            id="m-address"
            className="input-control"
            maxLength={500}
            disabled={disabled || submitting}
            value={values.businessAddress ?? ''}
            onChange={(e) => setValues({ ...values, businessAddress: e.target.value })}
            placeholder="100 Market St, San Francisco, CA"
          />
        </div>
      </div>

      <div className="form-field">
        <label htmlFor="m-curr">Allowed Currencies (ISO 4217 comma-separated)</label>
        <input
          id="m-curr"
          className="input-control mono"
          required
          disabled={disabled || submitting}
          value={values.currencies}
          onChange={(e) => setValues({ ...values, currencies: e.target.value })}
          placeholder="USD, EUR, JPY"
        />
      </div>

      <div className="two-col-grid">
        <div className="form-field">
          <label htmlFor="m-prov">Default Provider (optional)</label>
          <input
            id="m-prov"
            className="input-control"
            maxLength={64}
            disabled={disabled || submitting}
            value={values.defaultProvider}
            onChange={(e) => setValues({ ...values, defaultProvider: e.target.value })}
            placeholder="mock"
          />
        </div>

        <div className="form-field">
          <label htmlFor="m-limit">Max Payment Amount (Minor Units, optional)</label>
          <input
            id="m-limit"
            className="input-control mono"
            type="number"
            min={1}
            step={1}
            disabled={disabled || submitting}
            value={values.maxAmount}
            onChange={(e) => setValues({ ...values, maxAmount: e.target.value })}
            placeholder="e.g. 100000"
          />
        </div>
      </div>

      <div className="form-field">
        <label htmlFor="m-domains">Allowed Return Domains (comma-separated, optional)</label>
        <input
          id="m-domains"
          className="input-control mono"
          disabled={disabled || submitting}
          value={values.allowedDomains}
          onChange={(e) => setValues({ ...values, allowedDomains: e.target.value })}
          placeholder="checkout.acme.com, localhost"
        />
      </div>

      <div className="form-actions">
        <button type="button" className="btn" onClick={onCancel} disabled={submitting}>
          Cancel
        </button>
        <button type="submit" className="btn btn-primary" disabled={disabled || submitting}>
          {submitting ? 'Saving...' : submitLabel}
        </button>
      </div>
    </form>
  );
}
