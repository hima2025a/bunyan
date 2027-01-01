import { readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { defineConfig } from '@playwright/test';

// المنفذ يختاره scripts/e2e.mjs قبل التشغيل (منفذ حر + قتل أي خادم قديم)،
// ويُقرأ هنا من ملف. الاختيار داخل الإعداد نفسه خطر: Playwright يقرأه أكثر من مرة.
const port = (() => {
  try {
    const fromFile = Number(readFileSync(join(tmpdir(), 'bunyan-e2e-port'), 'utf8').trim());
    return Number.isFinite(fromFile) && fromFile > 0 ? fromFile : 5096;
  } catch {
    return 5096;
  }
})();
const baseURL = `http://127.0.0.1:${port}`;
// ملف قاعدة جديد لكل تشغيل: لا نعيد استخدام ملفًا قديمًا قد يكون مقفولًا من تشغيل سابق.
const database = join(tmpdir(), `bunyan-e2e-${Date.now()}.db`);
process.env.BUNYAN_E2E_DB = database;

export default defineConfig({
  testDir: './e2e',
  timeout: 90_000,
  fullyParallel: false,
  workers: 1,
  reporter: [['list'], ['html', { open: 'never', outputFolder: '/tmp/playwright-report' }]],
  use: { baseURL, locale: 'ar-EG', trace: 'retain-on-failure' },

  webServer: {
    command: `dotnet run --project ../src/Bunyan.Api -c Release --no-build --urls ${baseURL}`,
    url: `${baseURL}/api/health`,
    // لا إعادة استخدام: تشغيل على خادم قديم يعني اختبار بناء قديم بدل الحالي.
    reuseExistingServer: false,
    timeout: 120_000,
    stdout: 'pipe',
    stderr: 'pipe',
    env: { BUNYAN_PROVIDER: 'Sqlite', BUNYAN_CONNECTION: `Data Source=${database}` },
  },
});
