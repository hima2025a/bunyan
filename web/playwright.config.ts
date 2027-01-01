import { defineConfig } from '@playwright/test';
// ملف قاعدة جديد لكل تشغيل: لا نعيد استخدام ملفًا قديمًا قد يكون مقفولًا من تشغيل سابق.
const database = `/tmp/bunyan-e2e-${Date.now()}.db`;
process.env.BUNYAN_E2E_DB = database;

export default defineConfig({
  testDir: './e2e',
  timeout: 90_000,
  fullyParallel: false,
  workers: 1,
  reporter: [['list'], ['html', { open: 'never', outputFolder: '/tmp/playwright-report' }]],
  use: { baseURL: 'http://127.0.0.1:5096', locale: 'ar-EG', trace: 'retain-on-failure' },

  webServer: {
    command: 'dotnet run --project ../src/Bunyan.Api -c Release --no-build --urls http://127.0.0.1:5096',
    url: 'http://127.0.0.1:5096/api/health',
    reuseExistingServer: false,
    timeout: 120_000,
    stdout: 'pipe',
    stderr: 'pipe',
    env: { BUNYAN_PROVIDER: 'Sqlite', BUNYAN_CONNECTION: `Data Source=${database}` },
  },
});
