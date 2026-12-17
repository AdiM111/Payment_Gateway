import { useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { ArrowLeft } from 'lucide-react';
import { Card, PageHeader } from '../../components/common';
import { MerchantForm } from '../../components/merchants/MerchantForm';
import { useToast } from '../../contexts/ToastContext';
import { ApiError } from '../../services/api/apiErrorHandler';
import { merchantService } from '../../services/merchantService';
import type { CreateMerchantRequest } from '../../types/gateway';

export function MerchantCreatePage() {
  const navigate = useNavigate();
  const { notify } = useToast();
  const [submitting, setSubmitting] = useState(false);
  const [apiError, setApiError] = useState<string | null>(null);

  const handleCreate = async (payload: CreateMerchantRequest) => {
    setSubmitting(true);
    setApiError(null);
    try {
      const created = await merchantService.createMerchant(payload);
      notify('success', 'Merchant registered', `${created.name} (${created.publicId}) created.`);
      navigate(`/admin/merchants/${created.publicId}`);
    } catch (err) {
      const msg =
        err instanceof ApiError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Merchant registration failed.';
      setApiError(msg);
      notify('error', 'Registration failed', msg);
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title="Register Merchant"
        subtitle="Provision a new merchant tenant with business contact metadata, currencies, and payment policies."
        actions={
          <Link to="/admin/merchants" className="btn">
            <ArrowLeft size={14} />
            <span>Back to Merchants</span>
          </Link>
        }
      />

      <Card title="Merchant Profile & Payment Policy">
        <MerchantForm
          submitLabel="Create Merchant"
          submitting={submitting}
          apiError={apiError}
          onSubmit={handleCreate}
          onCancel={() => navigate('/admin/merchants')}
        />
      </Card>
    </div>
  );
}
