// مشغّل اختبارات الواجهة: يختار منفذًا حرًا، يقتل أي خادم API قديم، ثم يشغّل Playwright.
// الاختيار هنا (لا داخل ملف الإعداد) لأن Playwright يقرأ الإعداد أكثر من مرة، فاختيار المنفذ داخله
// يعطي منفذين مختلفين للخادم والمتصفح.
import { execFileSync, spawnSync } from 'node:child_process';
import { createServer } from 'node:net';
import { writeFileSync } from 'node:fs';

const portFile = '/tmp/bunyan-e2e-port';

function freePort() {
  return new Promise((resolve, reject) => {
    const server = createServer();
    server.unref();
    server.on('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      server.close(() => resolve(port));
    });
  });
}

for (const pattern of ['Bunyan.Api', 'dotnet run --project ../src/Bunyan.Api']) {
  try {
    execFileSync('pkill', ['-9', '-f', pattern]);
  } catch {
    // لا شيء لقتله.
  }
}

const port = await freePort();
writeFileSync(portFile, String(port));

const result = spawnSync('npx', ['playwright', 'test', ...process.argv.slice(2)], { stdio: 'inherit' });
process.exit(result.status ?? 1);
