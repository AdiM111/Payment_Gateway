import { lazy } from 'react';
import { Navigate, Route, Routes } from 'react-router-dom';
import { DashboardLayout } from '../layouts/DashboardLayout';
import { LoginPage } from '../pages/Login/LoginPage';
import { ForgotPasswordPage } from '../pages/Login/ForgotPasswordPage';
import { ResetPasswordPage } from '../pages/Login/ResetPasswordPage';
import { ProtectedRoute } from './ProtectedRoute';

const DashboardPage = lazy(() =>
  import('../pages/Dashboard/DashboardPage').then((m) => ({ default: m.DashboardPage })),
);

const ChangePasswordPage = lazy(() =>
  import('../pages/Login/ChangePasswordPage').then((m) => ({ default: m.ChangePasswordPage })),
);
const MfaManagementPage = lazy(() =>
  import('../pages/Login/MfaManagementPage').then((m) => ({ default: m.MfaManagementPage })),
);
const MerchantsPage = lazy(() =>
  import('../pages/Merchants/MerchantsPage').then((m) => ({ default: m.MerchantsPage })),
);
const MerchantCreatePage = lazy(() =>
  import('../pages/Merchants/MerchantCreatePage').then((m) => ({ default: m.MerchantCreatePage })),
);
const MerchantDetailsPage = lazy(() =>
  import('../pages/Merchants/MerchantDetailsPage').then((m) => ({ default: m.MerchantDetailsPage })),
);
const MerchantEditPage = lazy(() =>
  import('../pages/Merchants/MerchantEditPage').then((m) => ({ default: m.MerchantEditPage })),
);
const PaymentsPage = lazy(() =>
  import('../pages/Payments/PaymentsPage').then((m) => ({ default: m.PaymentsPage })),
);
const PaymentDetailsPage = lazy(() =>
  import('../pages/Payments/PaymentDetailsPage').then((m) => ({ default: m.PaymentDetailsPage })),
);
const TransactionsPage = lazy(() =>
  import('../pages/Transactions/TransactionsPage').then((m) => ({ default: m.TransactionsPage })),
);
const RefundsPage = lazy(() =>
  import('../pages/Refunds/RefundsPage').then((m) => ({ default: m.RefundsPage })),
);
const RefundDetailsPage = lazy(() =>
  import('../pages/Refunds/RefundDetailsPage').then((m) => ({ default: m.RefundDetailsPage })),
);
const WebhooksPage = lazy(() =>
  import('../pages/Webhooks/WebhooksPage').then((m) => ({ default: m.WebhooksPage })),
);
const WebhookDetailsPage = lazy(() =>
  import('../pages/Webhooks/WebhookDetailsPage').then((m) => ({ default: m.WebhookDetailsPage })),
);
const WebhookDeliveriesPage = lazy(() =>
  import('../pages/Webhooks/WebhookDeliveriesPage').then((m) => ({ default: m.WebhookDeliveriesPage })),
);
const ApiCredentialsPage = lazy(() =>
  import('../pages/Credentials/ApiCredentialsPage').then((m) => ({ default: m.ApiCredentialsPage })),
);
const ApiCredentialDetailsPage = lazy(() =>
  import('../pages/Credentials/ApiCredentialDetailsPage').then((m) => ({ default: m.ApiCredentialDetailsPage })),
);
const LogsMonitoringPage = lazy(() =>
  import('../pages/Monitoring/LogsMonitoringPage').then((m) => ({ default: m.LogsMonitoringPage })),
);
const AuditLogsPage = lazy(() =>
  import('../pages/Monitoring/AuditLogsPage').then((m) => ({ default: m.AuditLogsPage })),
);
const OutboxMonitoringPage = lazy(() =>
  import('../pages/Monitoring/OutboxMonitoringPage').then((m) => ({ default: m.OutboxMonitoringPage })),
);
const ReconciliationPage = lazy(() =>
  import('../pages/Monitoring/ReconciliationPage').then((m) => ({ default: m.ReconciliationPage })),
);
const SystemMonitoringPage = lazy(() =>
  import('../pages/Monitoring/SystemMonitoringPage').then((m) => ({ default: m.SystemMonitoringPage })),
);

export function AppRoutes() {
  return (
    <Routes>
        <Route path="/login" element={<LoginPage />} />
        <Route path="/forgot-password" element={<ForgotPasswordPage />} />
        <Route path="/reset-password" element={<ResetPasswordPage />} />

        <Route
          element={
            <ProtectedRoute>
              <DashboardLayout />
            </ProtectedRoute>
          }
        >
          <Route path="/admin/dashboard" element={<DashboardPage />} />
          <Route
            path="/admin/change-password"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <ChangePasswordPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/mfa"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <MfaManagementPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/merchants"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <MerchantsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/merchants/new"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin']}>
                <MerchantCreatePage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/merchants/:merchantId"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <MerchantDetailsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/merchants/:merchantId/edit"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin']}>
                <MerchantEditPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/payments"
            element={
              <ProtectedRoute
                requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}
                requiredScopes={['payments:read']}
                allowEitherRoleOrScope
              >
                <PaymentsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/payments/:paymentId"
            element={
              <ProtectedRoute
                requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}
                requiredScopes={['payments:read']}
                allowEitherRoleOrScope
              >
                <PaymentDetailsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/transactions"
            element={
              <ProtectedRoute
                requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}
                requiredScopes={['payments:read']}
                allowEitherRoleOrScope
              >
                <TransactionsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/refunds"
            element={
              <ProtectedRoute
                requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}
                requiredScopes={['refunds:read']}
                allowEitherRoleOrScope
              >
                <RefundsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/refunds/:refundId"
            element={
              <ProtectedRoute
                requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}
                requiredScopes={['refunds:read']}
                allowEitherRoleOrScope
              >
                <RefundDetailsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/webhooks"
            element={
              <ProtectedRoute
                requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}
                requiredScopes={['webhooks:read']}
                allowEitherRoleOrScope
              >
                <WebhooksPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/webhooks/deliveries"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <WebhookDeliveriesPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/webhooks/:endpointId"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <WebhookDetailsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/api-credentials"
            element={
              <ProtectedRoute
                requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}
                requiredScopes={['payments:read']}
                allowEitherRoleOrScope
              >
                <ApiCredentialsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/api-credentials/:credentialId"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <ApiCredentialDetailsPage />
              </ProtectedRoute>
            }
          />
          <Route path="/admin/logs" element={<LogsMonitoringPage />} />
          <Route
            path="/admin/logs/audit"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <AuditLogsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/logs/outbox"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <OutboxMonitoringPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/logs/reconciliation"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <ReconciliationPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/audit-logs"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <AuditLogsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/outbox"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <OutboxMonitoringPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/reconciliation"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <ReconciliationPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/admin/system-monitoring"
            element={
              <ProtectedRoute requiredRoles={['SuperAdmin', 'Admin', 'Support', 'ReadOnly']}>
                <SystemMonitoringPage />
              </ProtectedRoute>
            }
          />

          {/* Phase 7.1 compatibility redirects */}
          <Route path="/" element={<Navigate to="/admin/dashboard" replace />} />
          <Route path="/merchants" element={<Navigate to="/admin/merchants" replace />} />
          <Route path="/payments" element={<Navigate to="/admin/payments" replace />} />
          <Route path="/transactions" element={<Navigate to="/admin/transactions" replace />} />
          <Route path="/refunds" element={<Navigate to="/admin/refunds" replace />} />
          <Route path="/webhooks" element={<Navigate to="/admin/webhooks" replace />} />
          <Route path="/credentials" element={<Navigate to="/admin/api-credentials" replace />} />
          <Route path="/monitoring" element={<Navigate to="/admin/logs" replace />} />
          <Route path="*" element={<Navigate to="/admin/dashboard" replace />} />
        </Route>
      </Routes>
  );
}
