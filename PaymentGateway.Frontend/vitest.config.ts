import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()],
  test: {
    environment: 'jsdom',
    pool: 'vmThreads',
    maxWorkers: 2,
    setupFiles: ['./src/test/setup.ts'],
    globals: true,
    css: false,
    testTimeout: 20_000,
    exclude: ['node_modules/**', 'dist/**', 'e2e/**'],
    coverage: {
      provider: 'v8',
      reporter: ['text', 'json-summary', 'lcov'],
      reportsDirectory: './coverage',
      include: ['src/**/*.{ts,tsx}'],
      exclude: [
        'src/main.tsx',
        'src/vite-env.d.ts',
        'src/__tests__/**',
        'src/test/**',
        'src/types/**',
      ],
      thresholds: {
        lines: 65,
        statements: 65,
      },
    },
  },
});
