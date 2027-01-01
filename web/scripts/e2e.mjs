// مشغّل اختبارات الواجهة — يعمل على لينكس وويندوز:
// يختار منفذًا حرًا (Node net)، يكتبه في ملف مؤقت (os.tmpdir)، ثم يشغّل Playwright.
// لا يستخدم pkill ولا /tmp، فلا يعتمد على أدوات نظام بعينها.
import { spawnSync } from 'node:child_process';
import { createServer } from 'node:net';
import { writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const portFile = join(tmpdir(), 'bunyan-e2e-port');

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

// بناء الـAPI قبل التشغيل: Playwright يستخدم --no-build، فتغيير في قاعدة أو خدمة
// يظل غير مختبر إن لم يُبنَ — وهذا سبّب فشلًا متكررًا في جولات سابقة.
const build = spawnSync('dotnet', ['build', '../src/Bunyan.Api', '-c', 'Release', '--nologo'], {
  stdio: 'inherit',
  shell: true,
});
if (build.status !== 0) {
  console.error('فشل بناء الـAPI قبل اختبار الواجهة.');
  process.exit(build.status ?? 1);
}

const port = await freePort();
writeFileSync(portFile, String(port));

// shell:true يجعل npx يعمل على ويندوز (npx.cmd) وعلى لينكس بنفس الأمر.
const result = spawnSync('npx', ['playwright', 'test', ...process.argv.slice(2)], {
  stdio: 'inherit',
  shell: true,
});
process.exit(result.status ?? 1);
