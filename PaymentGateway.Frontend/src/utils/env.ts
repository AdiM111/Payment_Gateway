export const env = {
  apiBaseUrl: (import.meta.env.VITE_API_BASE_URL as string | undefined)?.replace(/\/+$/, '') || 'http://localhost:5085',
  appEnv: (import.meta.env.VITE_APP_ENV as string | undefined) || 'development',
};
