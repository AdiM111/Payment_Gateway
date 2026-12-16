import { useCallback, useEffect, useState } from 'react';
import { systemService } from '../services/systemService';
import type { HealthReport, SystemInfo } from '../types/system';

interface ApiHealthState {
  loading: boolean;
  error: string | null;
  liveness: HealthReport | null;
  readiness: HealthReport | null;
  systemInfo: SystemInfo | null;
  refresh: () => Promise<void>;
}

export function useApiHealth(): ApiHealthState {
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [liveness, setLiveness] = useState<HealthReport | null>(null);
  const [readiness, setReadiness] = useState<HealthReport | null>(null);
  const [systemInfo, setSystemInfo] = useState<SystemInfo | null>(null);

  const refresh = useCallback(async () => {
    setLoading(true);
    setError(null);

    try {
      const [liveResult, readyResult, infoResult] = await Promise.allSettled([
        systemService.getLiveness(),
        systemService.getReadiness(),
        systemService.getSystemInfo(),
      ]);

      setLiveness(liveResult.status === 'fulfilled' ? liveResult.value : null);
      setReadiness(readyResult.status === 'fulfilled' ? readyResult.value : null);
      setSystemInfo(infoResult.status === 'fulfilled' ? infoResult.value : null);

      if (liveResult.status === 'rejected' && infoResult.status === 'rejected') {
        setError(liveResult.reason instanceof Error ? liveResult.reason.message : 'API unreachable.');
      } else if (readyResult.status === 'rejected') {
        setError(
          readyResult.reason instanceof Error
            ? `Readiness check degraded: ${readyResult.reason.message}`
            : 'Readiness check failed.',
        );
      }
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void refresh();
  }, [refresh]);

  return { loading, error, liveness, readiness, systemInfo, refresh };
}
