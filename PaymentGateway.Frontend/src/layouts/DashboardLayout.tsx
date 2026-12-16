import { Outlet } from 'react-router-dom';
import { Suspense, useState } from 'react';
import { Sidebar, Topbar } from '../components/layout';
import { ErrorBanner, LoadingSpinner } from '../components/common';
import { useApiHealth } from '../hooks/useApiHealth';
import { useAuth } from '../contexts/AuthContext';

export function DashboardLayout() {
  const [sidebarOpen, setSidebarOpen] = useState(false);
  const { loading, liveness } = useApiHealth();
  const { authNotice, clearNotice } = useAuth();

  const apiHealthy = liveness ? liveness.status === 'Healthy' : loading ? null : false;

  return (
    <div className="app-shell">
      <Sidebar isOpen={sidebarOpen} onClose={() => setSidebarOpen(false)} />
      <div className="main-area">
        <Topbar onOpenSidebar={() => setSidebarOpen(true)} apiHealthy={apiHealthy} />
        <main className="page-content">
          {authNotice && (
            <ErrorBanner
              title="Authentication Notice"
              message={authNotice}
              onRetry={clearNotice}
            />
          )}
          <Suspense
            fallback={
              <div style={{ padding: '48px', display: 'flex', justifyContent: 'center' }}>
                <LoadingSpinner label="Loading workspace module..." />
              </div>
            }
          >
            <Outlet />
          </Suspense>
        </main>
      </div>
    </div>
  );
}
