import { apiClient } from './apiClient';
import type { HealthReport, SystemInfo } from '../types/system';

export const systemService = {
  async getLiveness(): Promise<HealthReport> {
    const { data } = await apiClient.get<HealthReport>('/health/live');
    return data;
  },

  async getReadiness(): Promise<HealthReport> {
    const { data } = await apiClient.get<HealthReport>('/health/ready');
    return data;
  },

  async getSystemInfo(): Promise<SystemInfo> {
    const { data } = await apiClient.get<SystemInfo>('/api/v1/system/info');
    return data;
  },
};
