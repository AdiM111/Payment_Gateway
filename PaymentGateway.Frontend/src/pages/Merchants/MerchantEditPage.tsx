import { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { ArrowLeft } from 'lucide-react';
import {
  Card,
  ErrorBanner,
  LoadingSpinner,
  PageHeader,
} from '../../components/common';
import { MerchantForm } from '../../components/merchants/MerchantForm';
import { useToast } from '../../contexts/ToastContext';
import { ApiError, isRequestCanceled } from '../../services/api/apiErrorHandler';
import { merchantService } from '../../services/merchantService';
import type { CreateMerchantRequest, MerchantDto } from '../../types/gateway';
import { merchantDtoToFormValues } from '../../utils/merchantValidation';

export function MerchantEditPage() {
  const { merchantId } = useParams<{ merchantId: string }>();
  const navigate = useNavigate();
  const { notify } = useToast();

  const [merchant, setMerchant] = useState<MerchantDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  const loadMerchant = useCallback(
    async (signal?: AbortSignal) => {
      if (!merchantId) return;
      setLoading(true);
      setLoadError(null);
      try {
        const dto = await merchantService.getMerchant(merchantId, signal);
        setMerchant(dto);
      } catch (err) {
        if (!isRequestCanceled(err)) {
          setLoadError(err instanceof Error ? err.message : 'Unable to load merchant.');
        }
      } finally {
        setLoading(false);
      }
    },
    [merchantId],
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadMerchant(controller.signal);
    return () => controller.abort();
  }, [loadMerchant]);

  const handleUpdate = async (payload: CreateMerchantRequest) => {
    if (!merchantId || !merchant) return;
    setSubmitting(true);
    setSaveError(null);
    try {
      const updated = await merchantService.updateMerchant(merchantId, payload);
      notify('success', 'Merchant updated', `${updated.name} changes saved.`);
      navigate(`/admin/merchants/${updated.publicId}`);
    } catch (err) {
      const msg =
        err instanceof ApiError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Failed to update merchant.';
      setSaveError(msg);
      notify('error', 'Update failed', msg);
    } finally {
      setSubmitting(false);
    }
  };

  const isClosed = merchant?.status === 'Closed';

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '18px' }}>
      <PageHeader
        title={merchant ? `Edit Merchant · ${merchant.name}` : 'Edit Merchant'}
        subtitle={merchant ? `Public ID (immutable): ${merchant.publicId}` : ''}
        actions={
          <Link
            to={merchantId ? `/admin/merchants/${merchantId}` : '/admin/merchants'}
            className="btn"
          >
            <ArrowLeft size={14} />
            <span>Back</span>
          </Link>
        }
      />

      {loadError && <ErrorBanner message={loadError} onRetry={() => void loadMerchant()} />}

      {loading ? (
        <Card>
          <LoadingSpinner label="Loading merchant record..." />
        </Card>
      ) : (
        merchant && (
          <Card title="Update Merchant Configuration">
            {isClosed && (
              <ErrorBanner
                title="Immutable Closed Merchant"
                message="Backend domain rules forbid updating closed merchants."
              />
            )}
            <MerchantForm
              key={merchant.publicId + (merchant.updatedAtUtc ?? '')}
              initialValues={merchantDtoToFormValues(merchant)}
              submitLabel="Save Changes"
              submitting={submitting}
              apiError={saveError}
              disabled={isClosed}
              onSubmit={handleUpdate}
              onCancel={() => navigate(`/admin/merchants/${merchant.publicId}`)}
            />
          </Card>
        )
      )}
    </div>
  );
}
